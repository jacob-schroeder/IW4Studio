using System.Text.Json;
using IW4.Formats.SourceFormat.Material;
using IW4.Formats.SourceFormat.Fx;
using IW4.Formats.SourceFormat.Image;
using IW4.Formats.SourceFormat.PhysCollmap;
using IW4.Formats.SourceFormat.PhysPreset;
using IW4.Formats.SourceFormat.RawFile;
using IW4.Formats.SourceFormat.Shader;
using IW4.Formats.SourceFormat.Sound;
using IW4.Formats.SourceFormat.Technique;
using IW4.Formats.SourceFormat.Techset;
using IW4.Formats.SourceFormat.XModel;
using IW4.Formats.SourceFormat.XAnim;
using IW4.Formats.SourceFormat.Weapon;
using IW4.Formats.SourceFormat.Tracer;
using IW4.Formats.RawFile;
using IW4.Game.Assets;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.XModel;
using IW4.Game.Assets.XAnim;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.Tracer;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Studio.Documents;
using IW4.Runtime.Assets.Images;
using IW4.Runtime.Assets.Sound;

namespace IW4.Studio.D3dbsp;

public static class FastFileSourceExporter
{
    /// <summary>Offline extraction only. Normal builds never open the original fastfile.</summary>
    public static int ExportBootstrap(string input, string imageLibrary, string output)
        => ExportSourceAssets(input, imageLibrary, output, Ps3MapStartupAssets.XModelNames,
            Ps3MapStartupAssets.FactionMaterialNames, bootstrap: true);

    public static int ExportSourceAssets(string input, string imageLibrary, string output,
        IReadOnlyList<string> modelNames, IReadOnlyList<string> materialNames, bool bootstrap = false,
        string? dependencyFastFile = null, IReadOnlyList<string>? fxNames = null,
        IReadOnlyList<string>? weaponNames = null, IReadOnlyList<string>? xanimNames = null,
        IReadOnlyList<string>? nativeXanimNames = null,
        IReadOnlyList<string>? rawFileNames = null)
    {
        string source = Path.GetFullPath(input);
        string destination = Path.GetFullPath(output);
        if (Directory.Exists(destination)) throw new IOException($"Output directory '{destination}' already exists.");
        using FastFileWorkspace workspace = bootstrap
            ? new FastFileDocumentService().OpenWithDefaultProfile(source)
            : new FastFileDocumentService().Open(new FastFileDocumentOpenRequest(source, Isolated.Instance));

        using FastFileWorkspace? dependency = dependencyFastFile is null ? null : new FastFileDocumentService().OpenWithDefaultProfile(dependencyFastFile);
        var roots = modelNames.Select(name => (XAssetType.XModel, name))
            .Concat(materialNames.Select(name => (XAssetType.Material, name)))
            .Concat((fxNames ?? []).Select(name => (XAssetType.Fx, name)))
            .Concat((weaponNames ?? []).Select(name => (XAssetType.Weapon, name)))
            .Concat((xanimNames ?? []).Select(name => (XAssetType.XAnim, name)))
            .Concat((nativeXanimNames ?? []).Select(name => (XAssetType.XAnim, name)))
            .Concat((rawFileNames ?? []).Select(name => (XAssetType.RawFile, name)));
        return Export(workspace, dependency, imageLibrary, destination, roots, bootstrap, xanimNames, nativeXanimNames, null);
    }

    public static void ExportRecoveredAssets(FastFileWorkspace workspace, string destination,
        IEnumerable<(XAssetType Type, string Name)> roots, Action<string> warning) =>
        Export(workspace, null, null, destination, roots, false, null, null, warning);

    private static int Export(FastFileWorkspace workspace, FastFileWorkspace? dependency, string? imageLibrary,
        string destination, IEnumerable<(XAssetType Type, string Name)> roots, bool bootstrap,
        IReadOnlyList<string>? xanimNames, IReadOnlyList<string>? nativeXanimNames, Action<string>? warning)
    {
        FastFileWorkspace[] inputs = dependency is null ? [workspace] : [workspace, dependency];
        var providers = inputs.SelectMany(inputWorkspace => inputWorkspace.LoadedZone.Context.AssetPool.Slots
            .SelectMany(slot => slot.Providers)
            .Where(provider => !provider.IsReferencePlaceholder && provider.Asset is BaseAsset)
            .OrderByDescending(provider => provider.Owner == inputWorkspace.LoadedZone.Context.ZoneOwner)
            .ThenBy(provider => provider.RegistrationSequence)
            .Select(provider => (BaseAsset)provider.Asset))
            .DistinctBy(AssetKey.FromDefinition).ToDictionary(AssetKey.FromDefinition);
        var sourceMaterials = imageLibrary is null ? null :
            new MaterialSourceCompiler(imageLibrary, Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3"));
        var imageResolvers = new Dictionary<GfxImageAsset, IGfxImagePayloadResolver>(ReferenceEqualityComparer.Instance);
        var soundResolvers = new Dictionary<SoundAliasListAsset, ISoundPayloadResolver>(ReferenceEqualityComparer.Instance);
        foreach (FastFileWorkspace inputWorkspace in inputs)
        foreach (var provider in inputWorkspace.LoadedZone.Context.AssetPool.Slots.SelectMany(slot => slot.Providers))
        {
            if (provider.IsReferencePlaceholder || provider.Asset is not (GfxImageAsset or SoundAliasListAsset)) continue;
            WorkspaceZone? zone = inputWorkspace.LoadedZones.FirstOrDefault(candidate =>
                candidate.LoadResult.Context.ZoneOwner == provider.Owner);
            if (zone is null) continue;
            if (provider.Asset is GfxImageAsset image)
                imageResolvers.TryAdd(image, zone.LoadResult.ImagePayloadResolver);
            else if (provider.Asset is SoundAliasListAsset sound)
                soundResolvers.TryAdd(sound, zone.LoadResult.SoundPayloadResolver);
        }
        BaseAsset Resolve(XAssetType type, string name)
        {
            AssetKey key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name);
            if (providers.TryGetValue(key, out BaseAsset? value)) return value;
            if (sourceMaterials is null)
                throw new InvalidDataException($"Missing {type} '{name}' in the loaded fastfiles.");
            return type switch
            {
                XAssetType.Image => sourceMaterials.LoadImage(name),
                XAssetType.Material => sourceMaterials.LoadMaterial(name),
                XAssetType.Techset => sourceMaterials.LoadTechniqueSet(name),
                XAssetType.VertexShader => sourceMaterials.LoadShader(name, MaterialShaderKind.Vertex),
                XAssetType.PixelShader => sourceMaterials.LoadShader(name, MaterialShaderKind.Pixel),
                _ => throw new InvalidDataException($"Source fastfile and disk library are missing full {type} '{name}'.")
            };
        }
        var pending = new Queue<BaseAsset>();
        var seen = new HashSet<AssetKey>();
        void Include(BaseAsset? asset)
        {
            if (asset is null) return;
            string name = asset.SerializedAssetName ?? throw new InvalidDataException("Bootstrap dependency has no name.");
            Enqueue(asset.SerializedAssetType, name);
        }
        void Enqueue(XAssetType type, string name)
        {
            if (!seen.Add(AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name))) return;
            try { pending.Enqueue(Resolve(type, name)); }
            catch (InvalidDataException exception) when (warning is not null) { warning(exception.Message); }
        }
        foreach (var (type, name) in roots) Enqueue(type, name);
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".extracting";
        Directory.CreateDirectory(staging);
        try
        {
            while (pending.TryDequeue(out BaseAsset? asset))
            {
                try
                {
                    switch (asset)
                    {
                        case WeaponAsset weapon:
                            new WeaponExchange().Unlink(staging, weapon);
                            if (weapon.Name == WeaponNativeExchange.SupportedWeaponName)
                            {
                                new WeaponNativeExchange().Unlink(staging, weapon);
                                foreach (var reference in WeaponNativeExchange.EnumerateDependencies(weapon))
                                    Enqueue(reference.Type, reference.Name);
                            }
                            break;
                        case TracerDefAsset tracer:
                            new TracerExchange().Unlink(staging, tracer);
                            new TracerNativeExchange().Unlink(staging, tracer);
                            Include(tracer.Material);
                            break;
                        case RawFileAsset rawFile:
                            string rawFileName = rawFile.Name ??
                                throw new InvalidDataException("RawFile dependency has no name.");
                            byte[] logicalContent = RawFileContentCodec.DecodeStrictSerializedContent(
                                rawFileName, rawFile);
                            new RawFileExchange().Unlink(staging, rawFile, logicalContent);
                            foreach (string graphName in WeaponNativeExchange.EnumerateRumbleGraphFiles(
                                rawFileName, logicalContent))
                                Enqueue(XAssetType.RawFile, graphName);
                            break;
                        case XAnimPartsAsset animation:
                            if (xanimNames?.Contains(animation.Name!, StringComparer.Ordinal) == true)
                                new XAnimExchange().Unlink(staging, animation);
                            if (nativeXanimNames?.Contains(animation.Name!, StringComparer.Ordinal) == true)
                                new XAnimNativeExchange().Unlink(staging, animation);
                            break;
                        case XModelAsset model:
                            foreach (MaterialAsset? material in model.Materials) Include(material);
                            Include(model.PhysPreset);
                            Include(model.PhysCollmap);
                            new XModelNativeExchange().Unlink(staging, model,
                                name => (XModelSurfsAsset)Resolve(XAssetType.XModelSurfs, name));
                            if (warning is not null)
                                new XModelExchange().Unlink(staging, model);
                            break;
                        case FxEffectDefAsset effect:
                            new FxExchange().Unlink(staging, effect);
                            foreach (FxElemDef element in effect.ElemDefs)
                            {
                                IncludeFx(element.EffectOnImpact.Name);
                                IncludeFx(element.EffectOnDeath.Name);
                                IncludeFx(element.EffectEmitted.Name);
                                foreach (FxElemDefVisuals visuals in element.VisualArray.Prepend(element.Visuals))
                                {
                                    Include(visuals.Material?.Material);
                                    Include(visuals.Model?.Model);
                                    if (visuals.Effect is { } runner) IncludeFx(runner.EffectDef.Name);
                                    if (visuals.Sound is { SoundName: { } soundName })
                                        Enqueue(XAssetType.Sound, soundName);
                                }
                                foreach (FxElemMarkVisuals mark in element.MarkVisualArray)
                                {
                                    Include(mark.Material0);
                                    Include(mark.Material1);
                                }
                            }
                            break;
                        case SoundAliasListAsset sound:
                            soundResolvers.TryGetValue(sound, out ISoundPayloadResolver? soundResolver);
                            new SoundAliasListExchange().Unlink(staging, sound, streamed =>
                            {
                                if (soundResolver is null)
                                    throw new InvalidDataException(
                                        $"Sound '{sound.AliasName}' needs streamed audio but has no provider payload resolver.");
                                if (!soundResolver.TryResolvePayload(streamed, out byte[] payload, out string reason))
                                    throw new InvalidDataException(
                                        $"Sound '{sound.AliasName}' needs streamed audio: {reason}");
                                return payload;
                            });
                            foreach (SndAlias alias in sound.Aliases)
                            {
                                if (!string.IsNullOrWhiteSpace(alias.SecondaryAliasName))
                                    Enqueue(XAssetType.Sound, alias.SecondaryAliasName);
                                if (!string.IsNullOrWhiteSpace(alias.ChainAliasName))
                                    Enqueue(XAssetType.Sound, alias.ChainAliasName);
                            }
                            break;
                        case PhysPresetAsset preset:
                            new PhysPresetExchange().Unlink(staging, preset);
                            break;
                        case PhysCollmapAsset collision:
                            new PhysCollmapExchange().Unlink(staging, collision);
                            break;
                        case MaterialAsset material:
                            new MaterialExchange().Unlink(staging, material);
                            Include(material.TechniqueSet);
                            foreach (var texture in material.Textures)
                            {
                                Include(texture.Image);
                                Include(texture.Water?.Image);
                            }
                            break;
                        case MaterialTechniqueSetAsset techniques:
                            new TechsetExchange().Unlink(staging, techniques);
                            foreach (MaterialTechniqueAsset technique in techniques.TechniqueSlots
                                         .Select(slot => slot.Technique).OfType<MaterialTechniqueAsset>())
                            {
                                new TechniqueExchange().Unlink(staging, technique);
                                foreach (MaterialPassAsset pass in technique.Passes)
                                {
                                    Include(pass.VertexShader);
                                    Include(pass.PixelShader);
                                }
                            }
                            break;
                        case MaterialShaderAsset shader:
                            new ShaderExchange().Unlink(staging, shader);
                            break;
                        case GfxImageAsset image:
                            if (imageResolvers.TryGetValue(image, out IGfxImagePayloadResolver? resolver))
                                NativeImageSourceExport.Unlink(staging, image, resolver);
                            else
                                new ImageExchange().UnlinkNative(staging, image,
                                    sourceMaterials?.ImageStreamPayloads.FirstOrDefault(pair =>
                                        AssetKey.FromDefinition(pair.Key).Equals(AssetKey.FromDefinition(image))).Value);
                            break;
                        default:
                            throw new NotSupportedException($"Bootstrap source export does not support {asset.SerializedAssetType}.");
                    }
                }
                catch (Exception exception) when (warning is not null &&
                    exception is InvalidDataException or NotSupportedException or JsonException)
                {
                    warning($"Cannot recover {asset.SerializedAssetType} '{asset.SerializedAssetName}'. {exception.Message}");
                }
                catch (Exception exception) when (exception is IOException or NotSupportedException or JsonException)
                {
                    throw new InvalidDataException($"Cannot extract {asset.SerializedAssetType} '{asset.SerializedAssetName}': {exception.Message}", exception);
                }
            }
            if (bootstrap)
            {
                GfxWorldAsset world = workspace.GetSingleTargetAsset<GfxWorldAsset>()
                    ?? throw new InvalidDataException("Bootstrap source must contain one GfxWorld.");
                var settings = new Ps3MapBootstrap
                {
                    Format = "iw4-ps3-map-bootstrap", Version = 1,
                    FragmentProgramUploadCapacity = world.FragmentProgramUploadCapacity,
                    LanguageMask = workspace.InitialLinkRequest.LanguageMask,
                    SelectedLanguageMask = workspace.InitialLinkRequest.SelectedLanguageMask
                };
                File.WriteAllText(Path.Combine(staging, Ps3MapBootstrap.FileName), JsonSerializer.Serialize(settings, Ps3MapBootstrap.JsonOptions));
            }
            Directory.Move(staging, destination);
            return seen.Count;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }

        void IncludeFx(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name)) Enqueue(XAssetType.Fx, name);
        }
    }
}
