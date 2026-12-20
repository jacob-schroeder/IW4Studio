using System.IO.Compression;
using System.Text;
using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Linker.Contracts;
using IW4.Linker.D3dbsp;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using MapConverter.CommandLine;
using MapConverter.Game.IW3.Rules;
using MapConverter.Game.IW4.PC.Images;
using MapConverter.Game.IW4.PC.Readers;
using MapConverter.Game.IW4.PC.Rules;
using static MapConverter.Game.IW4.PS3.Conversion.Ps3MapPackage;

namespace MapConverter.Game.IW4.PC.Conversion;

internal static class Iw4PcMapConverter
{
    internal static MapConversionReport Convert(MapConverterOptions options, CancellationToken token)
    {
        if (options.LoadPath is null || options.IwdPath is null || options.SourceFastFileDirectory is null ||
            options.WorldTemplatePath is not null || options.SourceLibraryDirectory is not null ||
            options.ImageFileIndex is not (null or -1))
            throw new ArgumentException("IW4 PC conversion requires a load fastfile, IWD and PS3 fastfile directory.");
        string map = Path.GetFileNameWithoutExtension(options.MapPath);
        string output = Path.GetFullPath(options.OutputDirectory);
        string[] names = [map + ".ff", map + "_load.ff", map + ".pak", map + "_ui.ff"];
        string[] destinations = names.Select(name => Path.Combine(output, name)).ToArray();
        var files = Directory.EnumerateFiles(options.SourceFastFileDirectory, "*.ff")
            .Where(path => !path.EndsWith("_load.ff", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();
        var shared = files.Where(path => Path.GetFileName(path) is "code_post_gfx_mp.ff" or "common_mp.ff");
        var maps = files.Where(path => Path.GetFileName(path).StartsWith("mp_", StringComparison.Ordinal));
        if (options.BootstrapFastFilePath is { } preferred) maps = maps.Prepend(preferred);
        if (!maps.Any()) throw new InvalidDataException("No native PS3 multiplayer fastfiles found.");
        var campaign = files.Where(path => Path.GetFileName(path) is not
            ("code_post_gfx.ff" or "common.ff" or "ui.ff" or "ui_mp.ff" or "patch_mp.ff" or "iw4_credits.ff") &&
            !Path.GetFileName(path).StartsWith("so_", StringComparison.Ordinal));
        string[] donors = shared.Concat(maps).Concat(campaign).DistinctBy(Path.GetFullPath).ToArray();
        string[] inputs = [options.MapPath, options.LoadPath, options.IwdPath, .. donors];
        MapOutputPublication.ValidateDestinations(destinations, inputs);
        using var archive = ZipFile.OpenRead(options.IwdPath);
        var images = new Iw4PcImages(archive);
        var load = Iw4PcZone.Read(options.LoadPath, images, token);
        var briefing = load.OfType<MaterialAsset>().Single(m => m.Info.Name == "$levelbriefing");
        GfxImageAsset source = briefing.Textures.Single().Image ??
            throw new InvalidDataException("The loading material has no image.");
        if (source.Name is not { Length: > 0 } loadingName || IsExternal(source))
            throw new InvalidDataException($"Missing loading image '{source.Name}' in the IWD.");
        var (loading, preview) = images.Screens(loadingName);

        var assets = Iw4PcZone.Read(options.MapPath, images, token).DistinctBy(AssetKey.FromDefinition).ToList();
        var world = assets.OfType<GfxWorldAsset>().Single();
        var clip = assets.OfType<ClipMapAsset>().Single();
        if (world.Name != $"maps/mp/{map}.d3dbsp" || clip.Name != world.Name || clip.MapEnts?.Name != world.Name)
            throw new InvalidDataException("The IW4 PC world, collision and entity names must match the input map.");
        assets.Add(D3dbspAssetLinker.CreatePs3DmConfigStringBaseline(world.Name, clip.Checksum));
        ApplyMapOverrides(archive, map, assets);
        Iw4PcWeapons.Add(archive, map, options.SourceFastFileDirectory, assets, token);
        var warnings = new List<string>();
        var callsigns = AddCallsigns(assets, Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3"));
        var owned = assets.Where(a => !IsExternal(a)).Select(AssetKey.FromDefinition).ToHashSet();
        LinkAssetPool providers = callsigns.Providers.WithoutProviders(owned.Except(callsigns.RootKeys));
        var nativeRoots = callsigns.RootKeys.ToHashSet();
        providers = Iw4PcNativeAssets.Resolve(providers, donors, assets, nativeRoots,
            Iw4PcSoundRules.RuntimeAliases(map), warnings, token);
        var arena = ReadArena(options.MapPath, map);
        var stockRoots = new List<AssetKey>();
        bool arctic = Iw4PcFactionRules.UsesArcticRoster(options.Factions, arena.Allies, arena.Axis, arena.Environment);
        foreach (var (file, bindings) in Iw4PcMapAssetRules.StockBindings(map, arctic, Ps3MapStartupAssets.XModelNames))
            providers = Iw4PcStockAssets.Bind(providers, assets, stockRoots,
                Path.Combine(options.SourceFastFileDirectory, file), bindings, token);

        token.ThrowIfCancellationRequested();
        foreach (var image in assets.OfType<GfxImageAsset>().Append(loading).Append(preview))
            Iw4PcImageRules.RequireZoneOwnership(image);
        var package = ImageFilePackager.Package(images.Parts, 1);
        var references = package.References.ToDictionary(pair => pair.Key, pair => pair.Value.Single());
        var roots = assets.Where(a => !IsProviderOnly(a))
            .OrderBy(a => Iw4PcMapAssetRules.AfterWorldGeometry(a.SerializedAssetType))
            .ThenBy(RootRank).ToArray();
        byte[] mapBytes = LinkAndPackage(map, roots, assets.Where(IsProviderOnly).ToArray(), references,
            providers, nativeRoots, stockRoots);
        byte[] loadBytes = Ps3LoadZoneBuilder.Build(map + "_load", loading,
            loading.PayloadByteCount == 0 ? package.References[AssetKey.FromDefinition(loading)] : [],
            load.OfType<RawFileAsset>().Single(a => a.Name == map + "_load"));
        var text = options.UiTextOverride ?? (arena.Title, arena.Description);
        byte[] uiBytes = Ps3MapUiZoneBuilder.Build(MapUiRules.PreviewName(map), preview,
            MapUiRules.CustomLocalizations(map, text.Title, text.Description, options.Factions));

        string stage = Directory.CreateTempSubdirectory("iw4pc-").FullName;
        try
        {
            byte[][] payloads = [mapBytes, loadBytes, package.Bytes, uiBytes];
            string[] staged = names.Select(name => Path.Combine(stage, name)).ToArray();
            for (int i = 0; i < payloads.Length; i++) File.WriteAllBytes(staged[i], payloads[i]);
            token.ThrowIfCancellationRequested();
            MapOutputPublication.Publish(staged.Zip(destinations).ToArray(), inputs);
        }
        finally { Directory.Delete(stage, recursive: true); }
        return new MapConversionReport([.. destinations,
            $"IW4 PC to PS3 - {world.SurfaceCount} surfaces, {clip.NumBrushes} brushes, {images.Parts.Count} streamed images"], warnings);
    }

    private static (string Title, string Description, string Allies, string Axis, string Environment)
        ReadArena(string mapPath, string map)
    {
        string path = Path.ChangeExtension(mapPath, ".arena");
        string title = map, description = "", allies = "", axis = "", environment = "";
        if (File.Exists(path))
        {
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
            {
                string[] parts = line.Trim().Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2) continue;
                string value = parts[1].Trim('"');
                switch (parts[0])
                {
                    case "longname": title = value; break;
                    case "description": description = value; break;
                    case "allieschar": allies = value; break;
                    case "axischar": axis = value; break;
                    case "environment": environment = value; break;
                }
            }
        }
        return (title, description, allies, axis, environment);
    }

    private static void ApplyMapOverrides(ZipArchive archive, string map, List<BaseAsset> assets)
    {
        string[] paths = [$"maps/mp/{map}.gsc", $"maps/mp/{map}_fx.gsc", $"maps/mp/{map}_precache.gsc",
            $"maps/createart/{map}_art.gsc", $"maps/createfx/{map}_fx.gsc", $"vision/{map}.vision"];
        foreach (string path in paths)
        {
            if (archive.GetEntry(path) is not { } entry) continue;
            byte[] bytes = Iw4PcScriptRules.ApplyMapScript(map, path, ReadText(entry));
            var raw = new RawFileAsset { Name = path, Buffer = bytes, Len = bytes.Length - 1 };
            int index = assets.FindIndex(a => a is RawFileAsset file && file.Name == path);
            if (index < 0) assets.Add(raw);
            else assets[index] = raw;
        }
        if (archive.GetEntry($"maps/mp/{map}.d3dbsp.ents") is not { } ents) return;
        var source = assets.OfType<MapEntsAsset>().Single();
        byte[] entities = ReadText(ents);
        assets[assets.IndexOf(source)] = new MapEntsAsset
        {
            Name = source.Name, EntityStringBytes = entities, NumEntityChars = entities.Length,
            EntityString = Encoding.Latin1.GetString(entities, 0, entities.Length - 1),
            Trigger = source.Trigger, Stages = source.Stages, StageCount = source.StageCount
        };

        static byte[] ReadText(ZipArchiveEntry entry)
        {
            if (entry.Length > 16 * 1024 * 1024) throw new InvalidDataException($"Oversized map text '{entry.FullName}'.");
            using var stream = entry.Open();
            byte[] bytes = new byte[entry.Length + 1];
            stream.ReadExactly(bytes.AsSpan(0, bytes.Length - 1));
            return bytes.Length > 1 && bytes[^2] == 0 ? bytes[..^1] : bytes;
        }
    }
}
