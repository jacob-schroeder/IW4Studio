using IW4.Studio.D3dbsp;
using IW4.Formats.SourceFormat.Character;
using IW4.Formats.SourceFormat.Gsc;
using IW4.Formats.SourceFormat.Material;
using IW4.Formats.SourceFormat.Physics;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation;

internal static class MapBuildPipeline
{
    internal static Task BuildBspAsync(MapDocument document, string outputPath,
        IReadOnlyDictionary<string, MaterialSource> materials, IReadOnlyDictionary<string, XModelSource> models,
        CancellationToken cancellationToken, string? sourcePath, IProgress<string>? progress = null) => Task.Run(() =>
    {
        string destination = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(destination) ?? throw new InvalidDataException("Choose a folder for the compiled map.");
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("The selected output folder no longer exists.");
        string assetName = $"maps/mp/{Path.GetFileNameWithoutExtension(destination)}.d3dbsp";
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Checking brushes, meshes and entities…");
        MapCompiler.ValidateNavigableSource(document);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Preparing prefabs and checking map build prerequisites…");
        MapDocument expanded = PrefabLibrary.ExpandForCompilation(document, sourcePath);
        materials = Cod4BuildMaterials.Prepare(materials, cancellationToken);
        MapBuildReadiness.RequireReady(document, expanded, materials);
        var bsp = MapCompiler.CompileExpanded(expanded, assetName, materials, models, cancellationToken, progress);
        string temporary = Path.Combine(directory,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report("Writing compiled BSP…");
            bsp.Write(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }, cancellationToken);

    internal static async Task<string> BuildAsync(MapDocument document, string sourcePath,
        IReadOnlyDictionary<string, MaterialSource> materials, IReadOnlyDictionary<string, XModelSource> models,
        string emitterAssetDirectory, string outputFolder, bool fastCompression, IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        sourcePath = Path.GetFullPath(sourcePath);
        outputFolder = Path.GetFullPath(outputFolder);
        if (!Directory.Exists(outputFolder)) throw new DirectoryNotFoundException("Choose an existing output folder.");
        string mapName = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(emitterAssetDirectory) ||
            !Directory.Exists(emitterAssetDirectory))
            throw new DirectoryNotFoundException(
                "Choose the raw asset library containing the map's materials, FX and sounds.");
        string assetName = $"maps/mp/{mapName}.d3dbsp";
        string token = Guid.NewGuid().ToString("N")[..8];
        string staging = Path.Combine(outputFolder, $".{mapName}-{token}.building");
        string destination = Path.Combine(outputFolder, $"{mapName}-{DateTime.Now:yyyyMMdd-HHmmss}-{token}");
        Directory.CreateDirectory(staging);
        bool compiledBspWritten = false;
        try
        {
            progress.Report("Preparing build files…");
            var materialRoots = new Dictionary<string, string>(StringComparer.Ordinal);
            string bspPath = Path.Combine(staging, mapName + ".d3dbsp");
            string fastFilePath = Path.Combine(staging, mapName + ".ff");
            string savedSource = Path.Combine(staging, mapName + ".map");
            MapDocument? prefabSnapshot = await Task.Run(() =>
            {
                progress.Report("Checking brushes, meshes and entities…");
                MapCompiler.ValidateNavigableSource(document);
                cancellationToken.ThrowIfCancellationRequested();
                MapDocument? snapshot = null;
                if (document.Entities.Any(PrefabLibrary.IsPrefab))
                {
                    snapshot = MapFile.WriteSnapshot(document, savedSource, out _);
                    PrefabLibrary.ExpandInstances(snapshot, sourcePath);
                }
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report("Checking map build prerequisites…");
                materials = Cod4BuildMaterials.Prepare(materials, cancellationToken, materialRoots);
                foreach (var material in materials.Values)
                    if (material.Cod4SourcePath is null && material.SourceDirectory is { } root &&
                        !WaterMaterialAuthoring.IsAuthoredMaterialName(material.Name))
                        materialRoots[$"materials/{material.Name}.json"] = root;
                MapBuildReadiness.RequireReady(document, snapshot ?? document, materials);
                return snapshot;
            }, cancellationToken).ConfigureAwait(false);
            MapDocument buildInputs = prefabSnapshot ?? document;
            MapEmitterScripts? emitters = MapEmitterScriptAuthoring.Create(buildInputs, mapName);
            MapMovingLightScripts? movingLights = MapMovingLightScripts.Create(buildInputs, mapName);
            MapFogScripts? fog = MapFogScripts.Create(buildInputs, mapName);
            IReadOnlyDictionary<string, string> soundVariantPaths = emitters?.WriteSoundVariants(staging, emitterAssetDirectory)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var mapRawFiles = new List<(string Name, string Path)>(emitters?.WriteTo(staging) ?? []);
            if (movingLights is not null) mapRawFiles.Add(movingLights.WriteTo(staging));
            if (fog is not null) mapRawFiles.Add(fog.WriteTo(staging));
            DestructiblePreset[] presets = buildInputs.Entities.Select(entity =>
            {
                DestructiblePresets.Validate(entity.Properties);
                return DestructiblePresets.Find(entity.Properties);
            }).OfType<DestructiblePreset>().Distinct().ToArray();
            string bootstrap = Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3");
            string[] precacheScripts = presets.Select(preset => preset.PrecacheRawFileName)
                .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if (precacheScripts.Length != 0)
                foreach (string name in precacheScripts.Append("animtrees/destructibles.atr"))
                {
                    string path = Path.Combine(emitterAssetDirectory, name);
                    if (!File.Exists(path)) path = Path.Combine(bootstrap, name);
                    mapRawFiles.Add((name, path));
                }
            string[] additionalModels = buildInputs.Entities
                .Where(entity => entity.ClassName is "script_model" or "misc_turret")
                .Select(entity => entity.Properties["model"]).Concat(presets.SelectMany(preset => preset.ModelNames))
                .Distinct(StringComparer.Ordinal).ToArray();
            var dependencies = CreateDependencyRequest(buildInputs, sourcePath, emitterAssetDirectory, bootstrap,
                emitters, presets, additionalModels, mapRawFiles, soundVariantPaths, materials, cancellationToken)
                with { MaterialSourceOverrides = materialRoots };
            cancellationToken.ThrowIfCancellationRequested();
            using var buildCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<FastFilePreparedSources> preflight = Task.Run(() =>
            {
                progress.Report("Checking all source asset dependencies before geometry and lighting…");
                try { return D3dbspFastFileBuilder.Prepare(dependencies with { CancellationToken = buildCancellation.Token }); }
                catch { buildCancellation.Cancel(); throw; }
            }, buildCancellation.Token);
            Task geometry = Task.Run(() =>
            {
                try
                {
                    progress.Report("Compiling geometry and lighting…");
                    // With no prefabs, dependency preflight can run while we write and parse the build source.
                    string? serializedExpandedMap = null;
                    MapDocument snapshot = prefabSnapshot ?? MapFile.WriteSnapshot(document, savedSource, out serializedExpandedMap);
                    string? cacheKey = MapBspBuildCache.CreateKey(snapshot, assetName, materials, models,
                        buildCancellation.Token, serializedExpandedMap);
                    if (cacheKey is not null && MapBspBuildCache.TryRestore(cacheKey, bspPath, buildCancellation.Token))
                        progress.Report("Reused unchanged compiled geometry and lighting.");
                    else
                    {
                        progress.Report("Preparing materials…");
                        var bsp = MapCompiler.CompileExpanded(snapshot, assetName, materials, models,
                            buildCancellation.Token, progress);
                        buildCancellation.Token.ThrowIfCancellationRequested();
                        progress.Report("Writing compiled BSP…");
                        bsp.Write(bspPath);
                        if (cacheKey is not null)
                            MapBspBuildCache.Store(cacheKey, bspPath, buildCancellation.Token);
                    }
                }
                catch { buildCancellation.Cancel(); throw; }
            }, buildCancellation.Token);
            await Task.WhenAll(preflight, geometry);
            cancellationToken.ThrowIfCancellationRequested();
            compiledBspWritten = true;
            progress.Report("Compiled BSP written.");
            if (emitters is not null)
            {
                progress.Report($"Exported {emitters.FxNames.Length} FX references and {emitters.SoundNames.Length} sound aliases to map scripts.");
            }
            progress.Report("Compiling source assets and included startup assets; linking the PS3 fastfile…");
            await Task.Run(() => D3dbspFastFileBuilder.Build(preflight.Result, bspPath, assetName,
                fastFilePath, additionalModels, fastCompression, cancellationToken, progress.Report), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(fastFilePath) || new FileInfo(fastFilePath).Length == 0)
                throw new InvalidDataException("Map linking completed without producing a fastfile.");
            progress.Report("Finalizing build output…");
            Directory.Move(staging, destination);
            string packagedImages = File.Exists(Path.Combine(destination, mapName + ".pak")) ? $", {mapName}.pak" : "";
            string packagedSounds = File.Exists(Path.Combine(destination, mapName + "_snd.pak")) ? $", {mapName}_snd.pak" : "";
            progress.Report($"Built {mapName}.map, {mapName}.d3dbsp, {mapName}.ff{packagedImages}{packagedSounds} in {destination}");
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                if (compiledBspWritten)
                {
                    string retained = destination + "-unpackaged";
                    Directory.Move(staging, retained);
                    progress.Report($"Packaging did not finish. Compiled BSP and build inputs retained in {retained}");
                }
                else Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static FastFileDependencyPreflightRequest CreateDependencyRequest(MapDocument document,
        string sourcePath, string assetDirectory, string bootstrapDirectory, MapEmitterScripts? emitters,
        IReadOnlyList<DestructiblePreset> presets, IReadOnlyCollection<string> additionalModels,
        IReadOnlyList<(string Name, string Path)> rawFiles, IReadOnlyDictionary<string, string> soundVariants,
        IReadOnlyDictionary<string, MaterialSource> materials,
        CancellationToken cancellationToken)
    {
        MapCompiler.ValidateVolumeMaterialUse(document);
        MapBrush[] glass = document.Brushes.Where(BrushGlass.IsGlass).ToArray();
        string? compassMaterial = MapStartupScript.FindCompassMaterial(Path.GetFileNameWithoutExtension(sourcePath),
            assetDirectory, document.Entities.Select(entity => entity.Properties));
        string[] materialNames = document.Entities.SelectMany(entity => entity.Brushes
                .Where(brush => !BrushGlass.IsGlass(brush) && !MapCompiler.IsLowerableInfoVolumeBrush(entity, brush))
                .SelectMany(brush => brush.Faces).Select(face => face.Material).Where(name => !SpatialBrushMaterial.IsSpatial(name)))
            .Concat(document.Terrains.Select(terrain => terrain.Material))
            .Concat(glass.SelectMany(BrushGlassCompiler.RequiredMaterialNames))
            .Concat(compassMaterial is null ? [] : new[] { compassMaterial })
            .Where(name => !CaulkMaterial.IsCaulk(name) && !ClipBrushMaterial.IsCollisionOnly(name) &&
                name != MapCompiler.TriggerMaterial)
            .Distinct(StringComparer.Ordinal).ToArray();
        string SourceName(string name)
        {
            if (!materials.TryGetValue(name, out MaterialSource? source)) return name;
            if (source.CatalogIssue is { } issue)
                throw new InvalidDataException($"Material '{name}' cannot compile. {issue}");
            return source.Name;
        }
        MapFactionSettings factions = MapFactionAuthoring.Read(document.World.Properties);
        return new FastFileDependencyPreflightRequest
        {
            AssetLibraryDirectory = Path.GetFullPath(assetDirectory),
            BootstrapDirectory = bootstrapDirectory,
            MaterialNames = materialNames.Select(SourceName).Distinct(StringComparer.Ordinal).ToArray(),
            ModelNames = document.Entities.Where(entity => entity.ClassName is "misc_model" or RuntimePhysicsAuthoring.ClassName)
                .Select(entity => entity.Properties["model"]).Concat(additionalModels)
                .Distinct(StringComparer.Ordinal).ToArray(),
            PhysPresetNames = glass.Select(brush => (BrushGlass.Read(brush) ??
                    throw new InvalidDataException("Configure glass settings before building.")).PhysPreset)
                .Distinct(StringComparer.Ordinal).ToArray(),
            FxNames = (emitters?.FxNames ?? []).Concat(presets.SelectMany(preset => preset.FxNames))
                .Distinct(StringComparer.Ordinal).ToArray(),
            SoundNames = (emitters?.SoundNames ?? []).Concat(presets.SelectMany(preset => preset.SoundNames))
                .Distinct(StringComparer.Ordinal).ToArray(),
            XAnimNames = presets.SelectMany(preset => preset.AnimationNames).Distinct(StringComparer.Ordinal).ToArray(),
            RawFilePaths = rawFiles.ToDictionary(file => file.Name, file => Path.GetFullPath(file.Path), StringComparer.Ordinal),
            SoundDefinitionPaths = soundVariants,
            WorldProperties = new Dictionary<string, string>(document.World.Properties, StringComparer.Ordinal),
            AuthoredWaterNames = materialNames.Where(WaterMaterialAuthoring.IsAuthoredMaterialName).ToArray(),
            TurretWeaponNames = document.Entities.Where(entity => entity.ClassName == "misc_turret")
                .Select(entity => entity.Properties["weaponinfo"]).Distinct(StringComparer.Ordinal).ToArray(),
            CharacterAssetsDirectory = factions.AlliesAssaultA?.CustomAssetFolder is not null ||
                factions.AxisAssaultA?.CustomAssetFolder is not null
                ? MapFactionAuthoring.GetCharacterAssetsDirectory(sourcePath) : null,
            CancellationToken = cancellationToken
        };
    }

}
