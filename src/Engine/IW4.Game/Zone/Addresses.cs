using IW4.Game.Pointers;
using System.Runtime.CompilerServices;

namespace IW4.Game.Zone;

public readonly record struct XBlockAddress(XFileBlockType BlockType, int Offset)
{
    public XBlockAddress Add(int byteOffset) => this with { Offset = checked(Offset + byteOffset) };
    public override string ToString() => $"{BlockType}:0x{Offset:X}";
}

public readonly record struct XAssetPoolAddress(XAssetType AssetType, int Slot, int RawValue)
{
    public override string ToString() => $"ASSET_POOL:{AssetType}[{Slot}]@0x{RawValue:X8}";
}

public readonly record struct XRuntimeAddress
{
    public XRuntimeAddressKind Kind { get; }
    public XBlockAddress? BlockAddress { get; }
    public XAssetPoolAddress? AssetPoolAddress { get; }

    private XRuntimeAddress(XBlockAddress block) =>
        (Kind, BlockAddress) = (XRuntimeAddressKind.BlockStream, block);

    private XRuntimeAddress(XAssetPoolAddress pool) =>
        (Kind, AssetPoolAddress) = (XRuntimeAddressKind.AssetPool, pool);

    public static XRuntimeAddress FromBlock(XBlockAddress address) => new(address);
    public static XRuntimeAddress FromAssetPool(XAssetPoolAddress address) => new(address);
    public static implicit operator XRuntimeAddress(XBlockAddress address) => new(address);

    public int RawValue => AssetPoolAddress?.RawValue ??
        (BlockAddress is XBlockAddress address ? XPointerCodec.Encode(address)
            : throw new InvalidOperationException("Runtime address has no backing address value."));

    public override string ToString()
    {
        if (Kind == XRuntimeAddressKind.AssetPool) return AssetPoolAddress?.ToString() ?? "ASSET_POOL:<missing>";
        if (Kind == XRuntimeAddressKind.BlockStream) return BlockAddress?.ToString() ?? "BLOCK:<missing>";
        return "<invalid runtime address>";
    }
}

public static class XAssetTypeFamilyCatalog
{
    internal static XAssetType Defined(XAssetType type, [CallerArgumentExpression(nameof(type))] string? name = null) =>
        Enum.IsDefined(type) ? type : throw new ArgumentOutOfRangeException(name, type, "XAsset type must be defined.");

    public static bool IsCanonicalFamily(XAssetType candidate) => Defined(candidate) != XAssetType.ColMapSp;

    public static XAssetType GetCanonicalFamily(XAssetType serializedType) =>
        Defined(serializedType) == XAssetType.ColMapSp ? XAssetType.ColMapMp : serializedType;
}

// Native no-op rows preserve their opaque header word and never register a provider.
public static class XAssetTypeDispatchCatalog
{
    public static bool IsNativeNoOp(XAssetType serializedType) =>
        XAssetTypeFamilyCatalog.Defined(serializedType) is XAssetType.UiMap or XAssetType.SndDriverGlobals
            or XAssetType.AiType or XAssetType.MpType or XAssetType.Character or XAssetType.XModelAlias;
}
