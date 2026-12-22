using IW4.Game.Zone;
using static IW4.Game.Pointers.XPointerCodec;

namespace IW4.Game.Pointers;

public static class XPointerCodec
{
    private const int Shift = 28, Mask = (1 << Shift) - 1;

    public static PointerType GetType(int value) => value switch
    {
        -2 => PointerType.Insert, -1 => PointerType.Inline,
        0 => PointerType.Null, _ => PointerType.Offset
    };

    // The low 28 bits store offset + 1 so the first byte of block zero has a nonzero pointer.
    public static int BlockIndex(int value) => value >>> Shift;
    public static int Offset(int value) => (value & Mask) - 1;

    public static int Encode(XBlockAddress address)
    {
        int block = (int)address.BlockType;
        if ((uint)block >= XFile.BlockCount)
            throw new ArgumentOutOfRangeException(nameof(address), address, "Invalid XFile block address.");
        int position = address.Offset;
        if ((uint)position >= Mask)
            throw new ArgumentOutOfRangeException(nameof(address), address, "XFile block offset cannot be encoded in 28 bits.");
        return (block << Shift) + position + 1;
    }

    public static bool TryDecodeBlockAddress(int value, out XBlockAddress address)
    {
        int block = BlockIndex(value);
        // A zero low word in a nonzero block decodes to offset -1.
        bool ok = block < XFile.BlockCount && GetType(value) == PointerType.Offset;
        address = ok ? new((XFileBlockType)block, Offset(value)) : default;
        return ok;
    }

    public static XBlockAddress Decode(int value) => TryDecodeBlockAddress(value, out var decoded)
        ? decoded : throw new InvalidDataException($"Runtime pointer 0x{value:X8} is not an XBlockAddress encoding.");

    internal static XBlockAddress? Packed(int raw) => TryDecodeBlockAddress(raw, out var decoded) ? decoded : null;
    internal static bool ReadsData(PointerType type) => type is PointerType.Insert or PointerType.Inline;
}

public readonly record struct XPointer<T>
{
    public int Raw { get; }
    public int Value => Raw;
    public XPointerResolutionMode ResolutionMode { get; }
    public XBlockAddress? CellAddress { get; }
    public PointerType Type => XPointerCodec.GetType(Raw);
    public XBlockAddress? PackedAddress => Packed(Raw);
    public bool ConsumesSource => ReadsData(Type);
    public XPointerReference Untyped => new(Raw, Type, ResolutionMode, PackedAddress, CellAddress);

    public XPointer(int raw) : this(raw, XPointerResolutionMode.None, null) { }
    public XPointer(int raw, XPointerResolutionMode resolutionMode) : this(raw, resolutionMode, null) { }
    public XPointer(int raw, XPointerResolutionMode resolutionMode, XBlockAddress? cellAddress) =>
        (Raw, ResolutionMode, CellAddress) = (raw, resolutionMode, cellAddress);

    public override string ToString() => PackedAddress is XBlockAddress target
        ? $"0x{Raw:X8} {Type} {ResolutionMode}->{target}" : $"0x{Raw:X8} {Type}";
}

public readonly record struct XPointerReference(int Raw, PointerType Type, XPointerResolutionMode ResolutionMode,
    XBlockAddress? PackedAddress, XBlockAddress? CellAddress)
{
    public bool ConsumesSource => ReadsData(Type);
    public XPointer<T> AsPointer<T>() => new(Raw, ResolutionMode, CellAddress);
    public static XPointerReference FromRaw(int raw, XPointerResolutionMode resolutionMode = XPointerResolutionMode.None,
        XBlockAddress? cellAddress = null) => new(raw, XPointerCodec.GetType(raw), resolutionMode, Packed(raw), cellAddress);
}
