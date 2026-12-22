using IW4.Game.Zone;
using T = IW4.Game.Zone.XAssetType;

namespace IW4.Runtime.Assets;

public sealed record XAssetTypeRuntimeMetadata(T SerializedType, T CanonicalType, XAssetRuntimeDisposition Disposition, int SerializedRootSize,
    int NativePoolCopySize, bool HasReleaseLifecycle, bool AllowsFallbackPromotion)
{
    public bool HasCanonicalRegistration => Disposition == XAssetRuntimeDisposition.Canonical || Disposition == XAssetRuntimeDisposition.CanonicalAlias;
}

// Registration metadata describes each serialized family and its canonical pool behavior.
public static class XAssetTypeRuntimeMetadataCatalog
{
    public static IReadOnlyList<XAssetTypeRuntimeMetadata> All { get; } = new XAssetTypeRuntimeMetadata[]
    {
        Describe(T.PhysPreset, 44), Describe(T.PhysCollmap, 72), Describe(T.XAnim, 88), Describe(T.XModelSurfs, 36),
        Describe(T.XModel, 288), Describe(T.Material, 168), Describe(T.PixelShader, 24), Describe(T.VertexShader, 12),
        Describe(T.Techset, 156), Describe(T.Image, 80), Describe(T.Sound, 12), Describe(T.SndCurve, 136),
        Describe(T.LoadedSound, 28), Describe(T.ColMapSp, 256), Describe(T.ColMapMp, 256), Describe(T.ComMap, 16),
        Describe(T.GameMapSp, 56), Describe(T.GameMapMp, 8), Describe(T.MapEnts, 44), Describe(T.FxMap, 116),
        Describe(T.GfxMap, 648), Describe(T.LightDef, 16), Describe(T.UiMap, 0), Describe(T.Font, 24),
        Describe(T.MenuFile, 12), Describe(T.Menu, 752), Describe(T.Localize, 8), Describe(T.Weapon, 116),
        Describe(T.SndDriverGlobals, 0), Describe(T.Fx, 32), Describe(T.ImpactFx, 8), Describe(T.AiType, 0),
        Describe(T.MpType, 0), Describe(T.Character, 0), Describe(T.XModelAlias, 0), Describe(T.RawFile, 16),
        Describe(T.StringTable, 16), Describe(T.LeaderboardDef, 24), Describe(T.StructuredDataDef, 12),
        Describe(T.Tracer, 112), Describe(T.Vehicle, 720), Describe(T.AddonMapEnts, 36)
    };

    static readonly Dictionary<T, XAssetTypeRuntimeMetadata> index = All.ToDictionary(metadata => metadata.SerializedType);
    static XAssetTypeRuntimeMetadata Describe(T type, int size)
    {
        if (XAssetTypeDispatchCatalog.IsNativeNoOp(type) != (size == 0))
            throw new InvalidDataException($"Runtime disposition for {type} disagrees with the shared PS3 top-level dispatch catalog.");
        bool unique = type is T.ColMapSp or T.ColMapMp or T.GfxMap or T.ComMap;
        var kind = size == 0 ? XAssetRuntimeDisposition.NativeNoOp : type == T.ColMapSp ? XAssetRuntimeDisposition.CanonicalAlias : XAssetRuntimeDisposition.Canonical;
        return new(type, XAssetTypeFamilyCatalog.GetCanonicalFamily(type), kind, size, type == T.Weapon ? 0x684 : size,
            unique || type is T.Image or T.XModel, size > 0 && !unique);
    }

    public static XAssetTypeRuntimeMetadata Get(T assetType) => index.GetValueOrDefault(assetType) ??
        throw new KeyNotFoundException($"No XAsset runtime behavior is registered for {assetType}.");

    public static bool TryGet(T assetType, out XAssetTypeRuntimeMetadata? metadata) =>
        index.TryGetValue(assetType, out metadata);
}
