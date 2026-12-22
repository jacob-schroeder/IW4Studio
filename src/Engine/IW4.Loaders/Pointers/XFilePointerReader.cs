using System.Reflection;
using System.Collections.Concurrent;
using IW4.Game.Zone;
using IW4.Game.Pointers;
using IW4.Game.IO;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;
using IW4.Loaders.Database;

namespace IW4.Loaders.Pointers;

internal readonly record struct XPointerReadHandle(long Occurrence);
internal readonly record struct XPointerRead(XPointerReference Pointer, XPointerReadHandle? CaptureHandle);

// Serialized pointer cells may be copied into a block or read from an external loader object.
public sealed class XFilePointerReader(DbStreamState blocks, XAssetPool assetPool)
{
    const XPointerNullability Default = XPointerNullability.Unspecified;
    const XPointerResolutionMode None = XPointerResolutionMode.None;
    static readonly ConcurrentDictionary<Type, (string Name, int? Size)> Metadata = new();

    static (string Name, int? Size) Describe(Type? type)
    {
        if (type is null) return ("untyped pointer target", null);
        return Metadata.GetOrAdd(type, static assetType =>
        {
            if (assetType.IsArray) return ((assetType.GetElementType()?.Name ?? "unknown") + "[]", null);
            if (assetType == typeof(string)) return (assetType.Name, null);
            var size = assetType.GetField("SerializedSize", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
            return (assetType.Name, size?.FieldType == typeof(int) ? (int?)size.GetRawConstantValue() : null);
        });
    }

    static void CheckContract(XPointerNullability nullability)
    {
        if (!Enum.IsDefined(nullability))
            throw new ArgumentOutOfRangeException(nameof(nullability), nullability, "Unknown pointer nullability contract.");
    }

    static void Require(XPointerReference pointer, Type? type, XPointerNullability rule)
    {
        if (rule == XPointerNullability.Required && pointer.Type == PointerType.Null)
            throw new InvalidDataException($"Required {Describe(type).Name} pointer at {pointer.CellAddress?.ToString() ?? "an unknown cell"} is null.");
    }

    void PoolEntry(int raw, XAssetPoolEntry asset, Type? type, string? name, int? count)
    {
        name ??= Describe(type).Name;
        if (type != null && !type.IsAssignableFrom(asset.Asset.GetType()))
            throw new InvalidDataException($"Runtime pointer 0x{raw:X8} resolves to {asset.Asset.GetType().Name} in the XAsset pool, not requested target {type.Name}.");
        int length = asset.HeaderBytes.Length;
        int required = count ?? Describe(type).Size ?? length;
        if (required > length)
            throw new InvalidDataException($"Runtime pointer 0x{raw:X8} resolves to canonical {asset.AssetType} header with 0x{length:X} bytes; requested 0x{required:X} bytes for {name}.");
    }

    void Check(XPointerReference pointer, Type? type, int? byteCount = null, string? target = null,
        XPointerNullability rule = Default, XPointerReadHandle? capture = null)
    {
        if (byteCount is < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        if (rule != Default) CheckContract(rule);

        int raw = pointer.Raw;
        if (assetPool.TryResolve(raw, out XAssetPoolEntry? entry))
        {
            PoolEntry(raw, entry, type, target, byteCount);
            return;
        }
        if (pointer.PackedAddress is not { } address)
        {
            if (pointer.Type == PointerType.Offset)
                throw new InvalidDataException($"Runtime pointer 0x{raw:X8} is neither a registered XAsset-pool address nor an XBlockAddress.");
            return;
        }

        string name = target ?? Describe(type).Name;
        bool alias = pointer.ResolutionMode == XPointerResolutionMode.AliasCell;
        if (alias)
        {
            blocks.ValidateMaterializedRange(address, 4, name + " alias cell", raw);
            raw = blocks.ReadInt32(address);
            if (raw == 0)
            {
                if (rule == XPointerNullability.Required)
                    throw new InvalidDataException($"Required {name} pointer at {pointer.CellAddress?.ToString() ?? "an unknown cell"} resolves through alias cell {address} to a null object pointer.");
                return;
            }
            if (assetPool.TryResolve(raw, out entry))
            {
                PoolEntry(raw, entry, type, target, byteCount);
                return;
            }
            if (XPointerCodec.GetType(raw) != PointerType.Offset) return;
            address = XPointerCodec.Decode(raw);
        }
        if (type is null && byteCount is null && target is null) return;
        if (type == typeof(string))
        {
            blocks.ValidateMaterializedCString(address, name, raw);
            return;
        }
        int extent = byteCount ?? Describe(type).Size ?? 1;
        if (extent != 0) blocks.ValidateMaterializedRange(address, extent, name, raw);
        // The relocation for an alias encodes the intermediary cell, not the final target.
        if (!alias && byteCount.HasValue)
            blocks.CaptureBridge?.BindValidatedTarget(pointer, address, extent, capture);
    }

    public void ValidateOffsetPointer<T>(XPointerReference pointer) => Check(pointer, typeof(T));

    public void ValidateOffsetPointerRange(XPointerReference pointer, int byteCount, string targetName) =>
        Check(pointer, null, byteCount, targetName);
    public void ValidateOffsetPointerRange(XPointerReference pointer, Type targetType, int byteCount, string? targetName = null) =>
        Check(pointer, targetType, byteCount, targetName);
    public void ValidateOffsetPointerRange<T>(XPointerReference pointer, int byteCount, string? targetName = null) =>
        Check(pointer, typeof(T), byteCount, targetName);
    public void ValidateOffsetPointerRange<T>(XPointerReference pointer, int byteCount, XPointerNullability nullability, string? targetName = null) =>
        Check(pointer, typeof(T), byteCount, targetName, nullability);
    internal void ValidateOffsetPointerRange<T>(XPointerRead pointer, int byteCount, string? targetName = null) =>
        Check(pointer.Pointer, typeof(T), byteCount, targetName, capture: pointer.CaptureHandle);

    public int ReadAliasCellRaw(XPointerReference pointer)
    {
        if (pointer is not { Type: PointerType.Offset, ResolutionMode: XPointerResolutionMode.AliasCell })
            throw new InvalidDataException($"Pointer 0x{pointer.Raw:X8} is not a packed alias-cell pointer.");
        var at = pointer.PackedAddress ??
            throw new InvalidDataException($"Alias-cell pointer 0x{pointer.Raw:X8} has no packed source cell.");
        blocks.ValidateMaterializedRange(at, 4, "alias pointer cell", pointer.Raw);
        return blocks.ReadInt32(at);
    }

    public XPointerReference FromRaw(int raw, XPointerResolutionMode resolutionMode = None, XBlockAddress? cellAddress = null)
    {
        var pointer = XPointerReference.FromRaw(raw, resolutionMode, cellAddress);
        Check(pointer, null);
        return pointer;
    }

    public XPointer<T> FromRaw<T>(int raw, XPointerResolutionMode resolutionMode = None, XBlockAddress? cellAddress = null) =>
        FromRaw<T>(raw, resolutionMode, cellAddress, Default);

    public XPointer<T> FromRaw<T>(int raw, XPointerResolutionMode resolutionMode, XBlockAddress? cellAddress, XPointerNullability nullability)
    {
        CheckContract(nullability);
        var pointer = XPointerReference.FromRaw(raw, resolutionMode, cellAddress);
        Require(pointer, typeof(T), nullability);
        Check(pointer, typeof(T), rule: nullability);
        return new(raw, resolutionMode, cellAddress);
    }

    XPointerRead Consume(FastFileCursor cursor, XPointerResolutionMode mode, Type? type,
        XPointerNullability rule = Default, bool deferred = false)
    {
        if (deferred) CheckContract(rule);
        int offset = cursor.Offset;
        var bits = cursor.ReadInt32();
        if (!deferred && rule != Default) CheckContract(rule);
        var pointer = XPointerReference.FromRaw(bits, mode, cursor.AddressAt(offset));
        if (deferred) Require(pointer, type, rule);
        long? id = blocks.CaptureBridge?.RecordPointer(cursor, offset, pointer.CellAddress, pointer.Raw, pointer.ResolutionMode);
        if (!deferred)
        {
            Require(pointer, type, rule);
            Check(pointer, type, rule: rule);
        }
        return new(pointer, id.HasValue ? new XPointerReadHandle(id.Value) : null);
    }

    public XPointerReference ReadCell(FastFileCursor cursor, XPointerResolutionMode resolutionMode = None) =>
        Consume(cursor, resolutionMode, null).Pointer;
    internal XPointerRead ReadCellWithCaptureHandle(FastFileCursor cursor, XPointerResolutionMode resolutionMode = None) =>
        Consume(cursor, resolutionMode, null);
    public XPointer<T> ReadPointer<T>(FastFileCursor cursor, XPointerResolutionMode resolutionMode = None) =>
        Consume(cursor, resolutionMode, typeof(T)).Pointer.AsPointer<T>();
    public XPointer<T> ReadPointer<T>(FastFileCursor cursor, XPointerResolutionMode resolutionMode, XPointerNullability nullability) =>
        Consume(cursor, resolutionMode, typeof(T), nullability).Pointer.AsPointer<T>();
    public XPointer<T> ReadDeferredPointer<T>(FastFileCursor cursor, XPointerResolutionMode resolutionMode = None, XPointerNullability nullability = Default) =>
        Consume(cursor, resolutionMode, typeof(T), nullability, true).Pointer.AsPointer<T>();

    public bool HasInlinePayload(XPointerReference pointer) => pointer.ConsumesSource;

    XBlockAddress Relocate(XBlockAddress? cell, int alignment, XPointerReadHandle? handle)
    {
        var location = alignment <= 0 ? blocks.CurrentAddress : blocks.AllocateCurrent(alignment);
        if (cell is { } at) blocks.WriteInt32(at, XPointerCodec.Encode(location));
        else blocks.CaptureBridge?.BindInlineTarget(null, location, alignment, handle);
        return location;
    }

    public XBlockAddress PatchInlinePointerCell(XBlockAddress cellAddress, int raw, int alignment) =>
        XPointerReference.FromRaw(raw).Type is PointerType.Inline or PointerType.Insert
            ? Relocate(cellAddress, alignment, null)
            : throw new InvalidDataException($"Pointer cell {cellAddress} contains 0x{raw:X8}, not an inline/insert source sentinel.");

    public XBlockAddress PatchInlinePointerCell(XPointerReference pointer, int alignment) =>
        PatchInlinePointerCell(pointer.CellAddress ?? throw new InvalidDataException(
            $"Pointer 0x{pointer.Raw:X8} has no destination cell address to patch."), pointer.Raw, alignment);

    public XBlockAddress PatchInlinePointerCell<T>(XPointer<T> pointer, int alignment) =>
        PatchInlinePointerCell(pointer.Untyped, alignment);

    public XBlockAddress BeginInlinePayload(XPointerReference pointer, int alignment) =>
        BeginInlinePayload(new XPointerRead(pointer, null), alignment);

    internal XBlockAddress BeginInlinePayload(XPointerRead pointer, int alignment)
    {
        var reference = pointer.Pointer;
        return reference.Type is PointerType.Inline or PointerType.Insert
            ? Relocate(reference.CellAddress, alignment, pointer.CaptureHandle)
            : throw new InvalidDataException($"Pointer 0x{reference.Raw:X8} is not an inline/insert source sentinel.");
    }

    public string? LoadXString(FastFileCursor cursor, XBlockAddress pointerCellAddress, XPointer<string> pointer, int alignment = 0) =>
        StringAt(cursor, pointer.Untyped, alignment, pointerCellAddress);
    public string? LoadXString(FastFileCursor cursor, XBlockAddress pointerCellAddress, XPointerReference pointer, int alignment = 0) =>
        StringAt(cursor, pointer, alignment, pointerCellAddress);
    public string? LoadXString(FastFileCursor cursor, XPointer<string> pointer, int alignment = 0) =>
        StringAt(cursor, pointer.Untyped, alignment, null);
    public string? LoadXString(FastFileCursor cursor, XPointerReference pointer, int alignment = 0) =>
        StringAt(cursor, pointer, alignment, null);

    string? StringAt(FastFileCursor cursor, XPointerReference pointer, int alignment, XBlockAddress? cell)
    {
        switch (pointer.Type)
        {
            case PointerType.Null: return null;
            case PointerType.Offset:
                Check(pointer, typeof(string));
                return pointer.PackedAddress is { } address ? blocks.ReadCString(address) : null;
            default:
                if (!pointer.ConsumesSource) return null;
                if (cell is { } destination) PatchInlinePointerCell(destination, pointer.Raw, alignment);
                else PatchInlinePointerCell(pointer, alignment);
                return LoadXStringPayload(cursor);
        }
    }

    internal string LoadXStringPayload(FastFileCursor cursor)
    {
        var text = blocks.LoadCString(cursor, out _, out var id);
        blocks.CaptureBridge?.MarkXString(id ?? throw new InvalidDataException(
            "An XString load did not return its captured CString materialization occurrence."));
        return text;
    }

    public byte[]? LoadBytes(FastFileCursor cursor, XPointerReference pointer, int byteCount, int alignment = 0)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        if (pointer.Type != PointerType.Null)
        {
            if (pointer.PackedAddress is not null) Check(pointer, typeof(byte[]), byteCount, "byte[]");
            else if (pointer.ConsumesSource)
            {
                PatchInlinePointerCell(pointer, alignment);
                return blocks.Load(cursor, byteCount);
            }
        }
        return null;
    }

    public T? ReadNullableInline<T>(FastFileCursor cursor, XPointerReference pointer, Func<T> readPayload, int alignment = 0) where T : class
    {
        if (pointer.Type == PointerType.Null || !pointer.ConsumesSource) return null;
        BeginInlinePayload(pointer, alignment);
        return readPayload();
    }

    public T ReadRequiredInline<T>(FastFileCursor cursor, XPointerReference pointer, Func<T> readPayload, string ownerName, int alignment = 0)
    {
        if (!pointer.ConsumesSource)
            throw new InvalidDataException($"{ownerName} pointer 0x{pointer.Raw:X8} does not reference inline payload data.");
        BeginInlinePayload(pointer, alignment);
        return readPayload();
    }

    public void ReadInlinePayload(FastFileCursor cursor, XPointerReference pointer, Action readPayload, int alignment = 0)
    {
        if (pointer.ConsumesSource)
        {
            BeginInlinePayload(pointer, alignment);
            readPayload();
        }
    }

    public string? ReadCString(FastFileCursor cursor, XPointerReference pointer) =>
        ReadNullableInline<string>(cursor, pointer, cursor.ReadCString);
    public byte[]? ReadBytes(FastFileCursor cursor, XPointerReference pointer, int byteCount, int alignment = 0) =>
        ReadNullableInline(cursor, pointer, () => cursor.ReadBytes(byteCount), alignment);
}
