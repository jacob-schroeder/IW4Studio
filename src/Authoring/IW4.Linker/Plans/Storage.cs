using System.Numerics;
using System.Text;
using IW4.Game.ScriptStrings;
using static System.Buffers.Binary.BinaryPrimitives;
using BlockId = IW4.Game.Zone.XFileBlockType;
using Mode = IW4.Linker.Plans.LinkMaterializationKind;
using Populator = System.Func<IW4.Linker.Plans.LinkStorageSymbol, System.Collections.Generic.IEnumerable<IW4.Linker.Plans.LinkOperation>>;

namespace IW4.Linker.Plans;

internal enum LinkMaterializationKind { SourceBytes, RuntimeZeroFill, VirtualReservation, VertexReservation }

// Request-scoped physical identity. Equal names, values or bytes do not imply
// shared storage, and pending symbols support native forward and cyclic links.
internal sealed class LinkStorageSymbol
{
    public LinkStorageDefinition Definition { get; }

    private LinkStorageSymbol(LinkStorageDefinition body) => Definition = body;
    private LinkStorageSymbol Populate(Populator? build)
    {
        FreezeOperations(build?.Invoke(this) ?? []);
        return this;
    }

    public static LinkStorageSymbol SourceBytes(BlockId block, ReadOnlySpan<byte> sourceTemplate,
        int alignment, Populator? operations = null) =>
        CreateSourceBytes(block, sourceTemplate, alignment).Populate(operations);

    private static LinkStorageSymbol Owned(BlockId block, int alignment, byte[] bytes) =>
        new(new(block, bytes.Length, alignment, Mode.SourceBytes, bytes));

    internal static LinkStorageSymbol TakeOwnership(BlockId block, byte[] bytes, int alignment) =>
        Owned(block, alignment, bytes).Populate(null);

    internal static LinkStorageSymbol CreateSourceBytes(BlockId block, ReadOnlySpan<byte> sourceTemplate,
        int alignment) => Owned(block, alignment, sourceTemplate.ToArray());

    internal static LinkStorageSymbol CreatePendingSourceBytes(BlockId block, int byteLength, int alignment) =>
        new(new(block, byteLength, alignment, Mode.SourceBytes, null, true));

    public static LinkStorageSymbol SourceFree(BlockId block, int byteLength, int alignment,
        Mode kind, Populator? operations = null) =>
        kind == Mode.SourceBytes
            ? throw new ArgumentException("Source-free storage requires a source-free materialization kind.", nameof(kind))
            : new LinkStorageSymbol(new(block, byteLength, alignment, kind, null)).Populate(operations);

    internal void FreezeOperations(IEnumerable<LinkOperation> operations) => Definition.FreezeOperations(operations);

    internal void FreezeSourceBytes(ReadOnlyMemory<byte> sourceTemplate, IEnumerable<LinkOperation> operations)
    {
        Definition.FreezeSourceTemplate(sourceTemplate);
        FreezeOperations(operations);
    }

    public static LinkStorageSymbol CString(ReadOnlySpan<byte> bytes) => SourceBytes(BlockId.LARGE, bytes, 1);
    public static LinkStorageSymbol CString(string value, string fieldPath) =>
        TakeOwnership(BlockId.LARGE, EncodeCString(value, fieldPath), 1);

    internal static byte[] EncodeCString(string value, string fieldPath)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        var chars = value.AsSpan();
        if (chars.Contains('\0')) throw new InvalidDataException($"{fieldPath} cannot contain NUL.");
        if (chars.ContainsAnyExceptInRange('\0', '\xff'))
            throw new InvalidDataException($"{fieldPath} must be representable as Latin-1.");

        var result = new byte[checked(chars.Length + 1)];
        if (Encoding.Latin1.GetBytes(chars, result) != chars.Length)
            throw new InvalidDataException($"{fieldPath} could not be encoded as Latin-1.");
        return result;
    }
}

internal sealed class LinkStorageDefinition
{
    private ReadOnlyMemory<byte>? data;
    private IReadOnlyList<LinkOperation>? steps;

    public BlockId Block { get; }
    public int ByteLength { get; }
    public int Alignment { get; }
    public Mode Kind { get; }
    public ReadOnlyMemory<byte> SourceTemplate => data is { } source ? source :
        Kind == Mode.SourceBytes
            ? throw new InvalidOperationException("Link storage source bytes have not been frozen.")
            : default;
    public IReadOnlyList<LinkOperation> Operations => steps ??
        throw new InvalidOperationException("Link storage operations have not been frozen.");

    internal LinkStorageDefinition(BlockId block, int byteLength, int alignment, Mode kind,
        ReadOnlyMemory<byte>? sourceTemplate, bool pendingSourceTemplate = false)
    {
        if (!Enum.IsDefined(block)) throw new ArgumentOutOfRangeException(nameof(block));
        if (byteLength < 0) throw new ArgumentOutOfRangeException(nameof(byteLength));
        if (!BitOperations.IsPow2(alignment)) throw new ArgumentOutOfRangeException(nameof(alignment));
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));

        string? problem = kind switch
        {
            Mode.SourceBytes when pendingSourceTemplate && sourceTemplate != null =>
                "Pending source-backed storage cannot begin with a byte template.",
            Mode.SourceBytes when !pendingSourceTemplate && sourceTemplate?.Length != byteLength =>
                "Source-backed storage requires exactly one immutable byte per destination byte.",
            Mode.SourceBytes => null,
            _ when pendingSourceTemplate || sourceTemplate != null =>
                "Source-free storage cannot retain or await a serialized byte template.",
            _ => null
        };
        if (problem != null) throw new ArgumentException(problem, nameof(sourceTemplate));

        problem = kind switch
        {
            Mode.RuntimeZeroFill when block != BlockId.RUNTIME => "Runtime zero-fill storage must target the RUNTIME block.",
            Mode.VirtualReservation when block != BlockId.VIRTUAL => "Virtual reservations must target the VIRTUAL block.",
            Mode.VertexReservation when block != BlockId.VERTEX => "Vertex reservations must target the VERTEX block.",
            _ => null
        };
        if (problem != null) throw new ArgumentException(problem, nameof(block));
        (Block, ByteLength, Alignment, Kind, data) = (block, byteLength, alignment, kind, sourceTemplate);
    }

    internal void FreezeSourceTemplate(ReadOnlyMemory<byte> sourceTemplate)
    {
        if (Kind != Mode.SourceBytes) throw new InvalidOperationException("Only source-backed storage owns a source template.");
        if (data != null) throw new InvalidOperationException("Link storage source bytes were frozen more than once.");
        if (ByteLength != sourceTemplate.Length) throw new InvalidDataException("Frozen source byte count does not match its physical allocation.");
        data = sourceTemplate;
    }

    internal void FreezeOperations(IEnumerable<LinkOperation> operations)
    {
        if (steps != null) throw new InvalidOperationException("Link storage operations were frozen more than once.");
        ArgumentNullException.ThrowIfNull(operations);
        var list = operations.Select(op => op ?? throw new ArgumentException("Link storage operations cannot contain null.", nameof(operations))).ToArray();
        if (Kind != Mode.SourceBytes && Array.Exists(list, op => op is not MaterializeStorageLinkOperation))
            throw new InvalidDataException($"Source-free {Kind} storage cannot contain serialized relocation cells.");
        steps = Array.AsReadOnly(list);
    }
}

internal readonly record struct LinkStorageCell
{
    public LinkStorageSymbol Owner { get; }
    public int Offset { get; }

    public LinkStorageCell(LinkStorageSymbol owner, int offset)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (offset < 0 || owner.Definition.ByteLength < offset) throw new ArgumentOutOfRangeException(nameof(offset));
        (Owner, Offset) = (owner, offset);
    }
}

// A non-XAsset publication cell, distinct from its target bytes and provider.
internal sealed class LinkAliasCellSymbol(LinkStorageView target)
{
    public LinkStorageView Target { get; } = target;
}

internal readonly record struct LinkStorageView
{
    public LinkStorageSymbol Storage { get; }
    public int Addend { get; }
    public int Length { get; }
    public int InlineAlignment { get; init; }
    internal LinkStorageRange? CompositeRange { get; }

    public LinkStorageView(LinkStorageSymbol storage, int addend, int length)
    {
        ArgumentNullException.ThrowIfNull(storage);
        var body = storage.Definition;
        if (addend < 0 || length < 0 || (long)addend + length > body.ByteLength)
            throw new ArgumentOutOfRangeException(nameof(addend), "Storage view lies outside its physical allocation.");
        (Storage, Addend, Length, InlineAlignment) = (storage, addend, length, body.Alignment);
    }

    public static LinkStorageView Whole(LinkStorageSymbol storage) => new(storage, 0, storage.Definition.ByteLength);

    private LinkStorageView(LinkStorageRange range, LinkStorageView head)
        : this(head.Storage, head.Addend, head.Length) => CompositeRange = range;

    internal static LinkStorageView Composite(IEnumerable<LinkStorageView> segments, int byteLength)
    {
        var group = new LinkStorageRange(segments, byteLength);
        return new(group, group.Segments[0]);
    }
}

// Keep adjacent segments separate when the loader recorded distinct allocations.
internal sealed class LinkStorageRange
{
    public int ByteLength { get; }
    public IReadOnlyList<LinkStorageView> Segments { get; }

    public LinkStorageRange(IEnumerable<LinkStorageView> segments, int byteLength)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var parts = segments.ToArray();
        if (parts.Length < 2) throw new ArgumentException("A composite storage range requires at least two physical segments.", nameof(segments));
        if (Array.Exists(parts, part => part.CompositeRange != null))
            throw new ArgumentException("Composite storage ranges cannot be nested.", nameof(segments));
        if (byteLength < 1 || byteLength != parts.Sum(part => part.Length))
            throw new ArgumentOutOfRangeException(nameof(byteLength), "Composite segment lengths must exactly cover the logical direct range.");
        (Segments, ByteLength) = (Array.AsReadOnly(parts), byteLength);
    }
}

internal sealed class LinkTemplateWriter
{
    private byte[]? buffer;
    public int Position { get; private set; }

    public LinkTemplateWriter(int byteLength) =>
        buffer = byteLength >= 0 ? new byte[byteLength] : throw new ArgumentOutOfRangeException(nameof(byteLength));

    private Span<byte> Claim(int count)
    {
        if (buffer == null) throw new InvalidOperationException("Storage template is already complete.");
        if (count < 0 || count > buffer.Length - Position)
            throw new InvalidOperationException("Storage template exceeds its fixed native size.");
        var slice = buffer.AsSpan(Position, count);
        Position += count;
        return slice;
    }

    public void WriteByte(byte value) => Claim(1)[0] = value;
    public void WriteBytes(ReadOnlySpan<byte> value) => value.CopyTo(Claim(value.Length));
    public void WriteInt32(int value) => WriteInt32BigEndian(Claim(4), value);
    public void WriteSingle(float value) => WriteSingleBigEndian(Claim(4), value);
    public void WriteUInt32(uint value) => WriteUInt32BigEndian(Claim(4), value);
    public void WriteUInt16(ushort value) => WriteUInt16BigEndian(Claim(2), value);
    public void Skip(int byteCount) => Claim(byteCount);

    public byte[] Complete()
    {
        var result = buffer ?? throw new InvalidOperationException("Storage template was completed more than once.");
        if (result.Length != Position)
            throw new InvalidOperationException($"Storage template wrote 0x{Position:X} of 0x{result.Length:X} bytes.");
        buffer = null;
        return result;
    }
}

internal abstract record LinkOperation;
internal readonly record struct ScriptStringValue(string? Text);

internal sealed record ScriptStringLinkOperation : LinkOperation
{
    public LinkStorageCell Cell { get; }
    public string? Text { get; }
    public ScriptStringHandle Handle { get; }
    public string FieldPath { get; }

    public ScriptStringLinkOperation(LinkStorageCell cell, ScriptStringReference value, string fieldPath)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        if (!value.HasResolvedValue)
            throw new NotSupportedException($"{fieldPath} retains nonzero zone-local index {value.RawLocalIndex} without semantic text.");
        (Cell, Text, Handle, FieldPath) = (cell, value.Text, value.RuntimeHandle, fieldPath);
    }
}

internal sealed record ProviderLinkOperation(LinkStorageCell Cell, AssetDependency Dependency) : LinkOperation;
// A logical name dependency has no relocation cell or materialized body.
internal sealed record DependencyOnlyLinkOperation(AssetDependency Dependency) : LinkOperation;
internal sealed record MaterializeStorageLinkOperation(LinkStorageSymbol Storage, string FieldPath) : LinkOperation;
internal sealed record PresenceStorageLinkOperation(LinkStorageCell Cell, LinkStorageView Target, string FieldPath) : LinkOperation;
internal sealed record AliasCellStorageLinkOperation(LinkStorageCell Cell, LinkAliasCellSymbol AliasCell,
    string FieldPath, LinkStorageSymbol? FirstPublicationMaterialization = null) : LinkOperation;
internal sealed record XStringLinkOperation(LinkStorageCell Cell, LinkStorageView Target, bool CanMaterializeRoot,
    string FieldPath) : LinkOperation;
internal sealed record DirectStorageLinkOperation(LinkStorageCell Cell, LinkStorageView Target,
    bool CanMaterializeRoot, string FieldPath, LinkStorageSymbol? StandaloneValue = null) : LinkOperation
{
    public int RequiredAddressAlignment { get; init; } = 1;
}
