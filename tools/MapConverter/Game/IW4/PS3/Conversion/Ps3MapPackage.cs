using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Studio.Documents;

namespace MapConverter.Game.IW4.PS3.Conversion;

internal static class Ps3MapPackage
{
    internal const int FragmentProgramUploadCapacity = 0x1a0000;
    private const uint LanguageMask = 1;

    internal static (LinkAssetPool Providers, IReadOnlySet<AssetKey> RootKeys,
        IReadOnlySet<uint> ReferencedImageFileIndices) AddCallsigns(
        List<BaseAsset> definitions, string bootstrapDirectory)
    {
        using var source = new FastFileDocumentService().Open(new FastFileDocumentOpenRequest(
            Path.Combine(bootstrapDirectory, "callsigns.ff"), Isolated.Instance));
        var assets = source.LoadedZone.Context.AssetPool.Slots
            .Select(slot => slot.CanonicalAsset).ToDictionary(AssetKey.FromDefinition);
        var owned = new HashSet<AssetKey>();
        foreach (LinkRoot root in source.InitialLinkRequest.Roots)
        {
            if (root.SerializedType is not (XAssetType.Material or XAssetType.StringTable) ||
                root.Intent is not (LinkRootIntent.Owned or LinkRootIntent.External) ||
                root.Asset is not { } key || !assets.TryGetValue(key, out BaseAsset? asset))
                throw new InvalidDataException("Invalid native callsign bootstrap root.");
            if (definitions.Any(existing => AssetKey.FromDefinition(existing) == key))
                throw new InvalidDataException($"The map already defines callsign asset {key}.");
            definitions.Add(asset);
            if (root.Intent == LinkRootIntent.Owned) owned.Add(key);
        }
        return (source.InitialLinkRequest.Assets, owned,
            source.LoadedZone.Header.ImageStreamEntries.Where(entry => !entry.IsEmpty)
                .Select(entry => entry.FileIndex).ToHashSet());
    }

    internal static bool IsProviderOnly(BaseAsset asset) => asset.SerializedAssetType is
        XAssetType.XModelSurfs or XAssetType.PhysPreset or XAssetType.PhysCollmap or
        XAssetType.Tracer or XAssetType.SndCurve or XAssetType.LoadedSound;

    internal static int RootRank(BaseAsset asset) => asset.SerializedAssetType switch
    {
        XAssetType.Image => 0,
        XAssetType.PixelShader or XAssetType.VertexShader => 1,
        XAssetType.Techset => 2,
        XAssetType.Material => 3,
        XAssetType.XModel or XAssetType.XAnim => 4,
        XAssetType.Fx => 5,
        XAssetType.Sound or XAssetType.LightDef => 6,
        XAssetType.MapEnts => 7,
        XAssetType.ComMap => 8,
        XAssetType.GameMapMp => 9,
        XAssetType.FxMap => 10,
        XAssetType.GfxMap => 11,
        XAssetType.ColMapMp => 12,
        XAssetType.StringTable => 13,
        XAssetType.RawFile => 14,
        XAssetType.Weapon => 15,
        _ => throw new InvalidDataException($"Unsupported PS3 output root type {asset.SerializedAssetType}.")
    };

    internal static byte[] LinkAndPackage(
        string zoneDescription,
        IReadOnlyList<BaseAsset> rootAssets,
        IReadOnlyList<BaseAsset> providerOnlyAssets,
        IReadOnlyDictionary<AssetKey, ImageFileStreamLanguageReferences>
            imageReferences,
        LinkAssetPool? bootstrapProviders = null,
        IReadOnlySet<AssetKey>? bootstrapRootKeys = null,
        IReadOnlyList<AssetKey>? additionalProviderRoots = null)
    {
        if ((bootstrapProviders is null) != (bootstrapRootKeys is null))
        {
            throw new ArgumentException(
                "Bootstrap providers and root keys must be supplied together.");
        }
        if (bootstrapRootKeys is not null)
        {
            foreach (AssetKey key in bootstrapRootKeys)
            {
                if (!rootAssets.Any(asset => AssetKey.FromDefinition(asset) == key))
                {
                    throw new InvalidDataException(
                        $"{zoneDescription} zone is missing bootstrap root {key}.");
                }
                if (!bootstrapProviders!.Providers.Any(provider =>
                        provider.Key == key && !provider.IsReferencePlaceholder))
                {
                    throw new InvalidDataException(
                        $"{zoneDescription} zone has no full bootstrap provider for {key}.");
                }
            }
        }

        var providers = new Dictionary<AssetKey, LinkAssetProviderSource>();
        foreach (BaseAsset asset in rootAssets.Concat(providerOnlyAssets))
        {
            AssetKey key = AssetKey.FromDefinition(asset);
            if (bootstrapRootKeys?.Contains(key) == true)
                continue;
            LinkAssetProviderSource source =
                asset is GfxImageAsset &&
                imageReferences.TryGetValue(key, out ImageFileStreamLanguageReferences? references)
                    ? new LinkAssetProviderSource(
                        asset,
                        imageStreamReferences: [references]).AsAuthoredDetached()
                    : new LinkAssetProviderSource(asset).AsAuthoredDetached();
            if (!providers.TryAdd(key, source) &&
                !ReferenceEquals(providers[key].Definition, asset))
            {
                bool existingExternal = IsExternal(providers[key].Definition);
                bool candidateExternal = IsExternal(asset);
                if (existingExternal && !candidateExternal)
                    providers[key] = source;
                else if (!existingExternal || candidateExternal)
                {
                    throw new InvalidDataException(
                        $"{zoneDescription} zone has conflicting providers for {key}.");
                }
            }
        }

        if (bootstrapProviders is not null)
        {
            HashSet<AssetKey> bootstrapFullKeys = bootstrapProviders.Providers
                .Where(provider => !provider.IsReferencePlaceholder)
                .Select(provider => provider.Key)
                .ToHashSet();
            AssetKey? collision = providers
                .Where(pair =>
                    !IsExternal(pair.Value.Definition) &&
                    bootstrapFullKeys.Contains(pair.Key))
                .Select(pair => (AssetKey?)pair.Key)
                .FirstOrDefault();
            if (collision is not null)
            {
                throw new InvalidDataException(
                    $"{zoneDescription} zone authors {collision.Value}, which " +
                    "conflicts with the scoped bootstrap XModel closure.");
            }
        }

        var roots = rootAssets
            .Select((asset, index) => CreateRoot(zoneDescription, index, asset))
            .ToList();
        foreach (AssetKey key in additionalProviderRoots ?? [])
            roots.Add(new LinkRoot($"mapconverter:{zoneDescription}:{roots.Count}:{key.Family.Type}",
                key.Family.Type, LinkRootIntent.Owned, key, key.NormalizedName, opaqueHeader: null));
        LinkAssetPool providerPool = bootstrapProviders is null
            ? new LinkAssetPool(providers.Values)
            : bootstrapProviders.WithHighestPrecedenceProviders(providers.Values);
        var request = new ZoneLinkRequest(
            providerPool,
            roots,
            LanguageMask,
            LanguageMask,
            []);
        ZoneLinkResult link = new ZoneLinker().Link(request);
        if (!link.Succeeded || link.DecodedBytes is not { } decodedBytes)
        {
            throw new InvalidDataException(
                $"{zoneDescription} fastfile link failed: " +
                string.Join("; ", link.Errors));
        }

        FastFilePackagingResult package = new FastFilePackager().PackageGreenfield(
            decodedBytes,
            link.LanguageMask,
            link.SelectedLanguageMask,
            link.ImageStreamLanguageTables);
        if (!package.Succeeded || package.Bytes is not { } bytes)
        {
            throw new InvalidDataException(
                $"{zoneDescription} fastfile packaging failed: " +
                string.Join(
                    "; ",
                    package.Errors.Select(error =>
                        $"{error.Code}: {error.Message}")));
        }
        return bytes.ToArray();
    }

    private static LinkRoot CreateRoot(
        string zoneDescription,
        int index,
        BaseAsset asset)
    {
        string name = asset.SerializedAssetName ??
            throw new InvalidDataException(
                $"{asset.SerializedAssetType} root has no serialized name.");
        bool external = name.StartsWith(",", StringComparison.Ordinal);
        return new LinkRoot(
            $"mapconverter:{zoneDescription}:{index}:{asset.SerializedAssetType}",
            asset.SerializedAssetType,
            external ? LinkRootIntent.External : LinkRootIntent.Owned,
            AssetKey.FromDefinition(asset),
            name,
            opaqueHeader: null);
    }

    internal static bool IsExternal(BaseAsset asset) =>
        asset.SerializedAssetName?.StartsWith(",", StringComparison.Ordinal) == true;
}
