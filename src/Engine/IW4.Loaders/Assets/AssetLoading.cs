using IW4.Game.Zone;
using IW4.Game.Pointers;
using IW4.Game.IO;
using IW4.Game.Assets;
using IW4.Runtime.Database;
using IW4.Loaders.Database;

namespace IW4.Loaders.Assets;

internal readonly ref struct AssetBlock
{
    readonly DbLoadExecutionContext db;

    public AssetBlock(DbLoadExecutionContext context, XFileBlockType block = XFileBlockType.LARGE)
    {
        db = context;
        db.Blocks.Push(block);
    }

    public void Dispose() => db.Blocks.Pop();
}

internal static class AssetData
{
    internal static void Check(string label, int used, int expected)
    {
        if (used != expected)
            throw new InvalidDataException($"{label} consumed 0x{used:X} bytes instead of 0x{expected:X}.");
    }

    internal static XPointer<T> Direct<T>(this FastFileCursor root, DbLoadExecutionContext db) where T : class =>
        db.PointerReader.ReadPointer<T>(root, XPointerResolutionMode.Direct);

    internal static ReadOnlyMemory<byte> InlineBytes(DbLoadExecutionContext db, FastFileCursor input,
        XPointerReference field, int size, int alignment, out XBlockAddress start, bool retain = false)
    {
        XBlockAddress? insert = null;
        if (field.Type == PointerType.Insert)
            insert = db.Blocks.AllocateInsertPointerCell();
        start = db.PointerReader.PatchInlinePointerCell(field, alignment);
        var data = retain ? db.Blocks.LoadPayload(input, size) : db.Blocks.LoadBorrowed(input, size, out _);
        if (insert is { } destination)
            db.Blocks.WriteInt32(destination, XPointerCodec.Encode(start));
        return data;
    }

    internal static InvalidDataException Unsupported(XPointerReference pointer, string label) =>
        new($"{label} pointer 0x{unchecked((uint)pointer.Raw):X8} has unsupported type {pointer.Type}.");
}

// Asset references go through provider registration. Each loader resolves its own nested data pointers.
public abstract class XAssetLoader<TAsset> where TAsset : BaseAsset
{
    protected XAssetLoader(XAssetType assetType, int serializedSize, string assetName) =>
        (AssetType, SerializedSize, AssetName) = (assetType, serializedSize, assetName);

    protected string AssetName { get; }
    protected XAssetType AssetType { get; }
    protected int SerializedSize { get; }
    protected virtual bool ValidatePackedPointerRange => true;

    public TAsset LoadFromAssetPointer(FastFileCursor cursor, XPointerReference pointer, DbLoadExecutionContext context)
    {
        if (pointer.Type is PointerType.Null)
            throw new InvalidDataException($"Top-level {AssetName} pointer is null.");
        return Decode(cursor, pointer, context, true)
            ?? throw new InvalidDataException($"Top-level {AssetName} pointer resolved to null.");
    }

    public TAsset? LoadFromPointer(FastFileCursor cursor, XPointerReference pointer, DbLoadExecutionContext context) =>
        pointer.Type == PointerType.Null ? null : Decode(cursor, pointer, context, false);

    TAsset? Decode(FastFileCursor input, XPointerReference pointer, DbLoadExecutionContext db, bool required) =>
        pointer.Type switch
        {
            PointerType.Inline or PointerType.Insert => LoadInline(input, pointer, db),
            PointerType.Offset => ResolvePackedPointer(pointer, db, required),
            _ => throw AssetData.Unsupported(pointer, AssetName)
        };

    protected virtual TAsset? ResolvePackedPointer(XPointerReference pointer, DbLoadExecutionContext context, bool requireAsset)
    {
        if (ValidatePackedPointerRange)
            context.PointerReader.ValidateOffsetPointerRange<TAsset>(pointer, SerializedSize, AssetName);
        var resolved = context.ResolveCanonicalAsset<TAsset>(pointer, AssetType);
        if (resolved is not null)
            context.PatchCanonicalAssetPointerCell(pointer, resolved,
                $"Packed {AssetName} pointer has no destination cell.", $"Canonical {AssetName} has no runtime address.");
        return resolved ?? HandleUnresolvedReference(pointer, context, requireAsset);
    }

    // A nullable source pointer does not make an unresolved non-null asset reference valid.
    protected virtual TAsset? HandleUnresolvedReference(XPointerReference pointer, DbLoadExecutionContext context,
        bool requireAsset) => throw new InvalidDataException(
            $"{AssetName} pointer 0x{unchecked((uint)pointer.Raw):X8} does not resolve to a canonical {AssetName} asset.");

    protected int? ResolveAndPatchAliasCell(XPointerReference pointer, DbLoadExecutionContext context)
    {
        if (pointer is not { Type: PointerType.Offset, ResolutionMode: XPointerResolutionMode.AliasCell })
            return null;
        var cell = pointer.CellAddress ??
            throw new InvalidDataException($"Alias-cell pointer 0x{pointer.Raw:X8} has no destination cell to patch.");
        var reader = context.PointerReader;
        int raw = reader.ReadAliasCellRaw(pointer);
        if (raw != 0)
        {
            if (XPointerCodec.GetType(raw) is not PointerType.Offset)
                throw new InvalidDataException($"Alias-cell pointer 0x{pointer.Raw:X8} resolved to unresolved sentinel 0x{raw:X8} for {AssetName}.");
            var value = XPointerReference.FromRaw(raw, XPointerResolutionMode.Direct, pointer.PackedAddress);
            reader.ValidateOffsetPointerRange<TAsset>(value, SerializedSize, AssetName);
        }
        context.Blocks.WriteInt32(cell, raw);
        return raw;
    }

    protected virtual TAsset LoadInline(FastFileCursor cursor, XPointerReference pointer, DbLoadExecutionContext context)
    {
        var occurrence = context.BeginProviderRegistration(pointer);
        using var staging = new AssetBlock(context, XFileBlockType.TEMP);
        return RegisterAsset(ReadInlineBody(cursor, pointer, context), occurrence, context);
    }

    protected TAsset ReadInlineBody(FastFileCursor cursor, XPointerReference pointer, DbLoadExecutionContext context) =>
        ReadBody(cursor, context.PointerReader.PatchInlinePointerCell(pointer, 4), context);

    protected abstract TAsset ReadBody(FastFileCursor cursor, XBlockAddress rootAddress, DbLoadExecutionContext context);

    protected virtual TAsset RegisterAsset(TAsset asset, ProviderRegistrationOccurrence providerRegistration,
        DbLoadExecutionContext context) => context.DB_AddXAsset(AssetType, asset.SerializedAssetName, asset, providerRegistration);

    // Decode the full root before loading its children. Readers that revisit the
    // root after a child load use the overload with an owned snapshot.
    internal FastFileCursor OpenRoot(FastFileCursor cursor, XBlockAddress address, DbLoadExecutionContext context, bool stream = false)
    {
        var bytes = context.Blocks.LoadBorrowed(cursor, SerializedSize, out var actual);
        return RootCursor(bytes, address, actual, AssetName, stream);
    }

    internal FastFileCursor OpenRoot(FastFileCursor cursor, XBlockAddress address, DbLoadExecutionContext context,
        out ReadOnlyMemory<byte> bytes, string? label = null)
    {
        bytes = context.Blocks.LoadMemory(cursor, SerializedSize, out var actual);
        return RootCursor(bytes, address, actual, label ?? AssetName, false);
    }

    static FastFileCursor RootCursor(ReadOnlyMemory<byte> bytes, XBlockAddress address, XBlockAddress actual,
        string label, bool stream)
    {
        if (actual != address)
        {
            string detail = stream ? "Load_Stream wrote its root" : "root loaded";
            throw new InvalidDataException($"{label} pointer patched to {address}, but {detail} at {actual}.");
        }
        return new(bytes, actual);
    }

    internal void CheckRoot(FastFileCursor root) => AssetData.Check(AssetName, root.Offset, SerializedSize);
}
