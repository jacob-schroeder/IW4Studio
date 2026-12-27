using System.Numerics;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using static System.Buffers.Binary.BinaryPrimitives;
using Block = IW4.Game.Zone.XFileBlockType;
using Resolver = System.Action<IW4.Linker.Plans.AssetDependency, IW4.Game.Zone.XBlockAddress, int>;

namespace IW4.Linker.Plans;

// Writes one source tape while advancing seven independent native destination
// cursors. TEMP scope exit rewinds its destination cursor.
internal sealed class ZoneEmissionWriter
{
    private const int Temp = (int)Block.TEMP;
    // Relocations address the writable buffer. Payloads without relocation
    // cells are inserted between its slices only after all patches are final.
    private readonly MemoryStream tape = new();
    private readonly List<(int Position, ReadOnlyMemory<byte> Payload)> payloads = [];
    private int borrowedLength;
    private readonly Stack<int> marks = new();
    private readonly int[] cursors = new int[XFile.BlockCount];
    private readonly uint[] extents = new uint[XFile.BlockCount];

    public int PatchPosition => (int)tape.Length;
    public int SourceLength => checked(PatchPosition + borrowedLength);
    public int GetPosition(Block block) => cursors[(int)block];

    public int? WriteTemplate(LinkStorageDefinition body)
    {
        var bytes = body.SourceTemplate;
        if (body.Operations.Count == 0 && !bytes.IsEmpty)
        {
            payloads.Add((PatchPosition, bytes));
            borrowedLength = checked(borrowedLength + bytes.Length);
            return null;
        }

        int position = PatchPosition;
        tape.Write(bytes.Span);
        return position;
    }

    public void WriteInt32(int value) => PatchInt32(ReserveSource(4), value);
    public void WriteUInt32(uint value) => PatchUInt32(ReserveSource(4), value);
    public void WriteUInt16(ushort value) => PatchUInt16(ReserveSource(2), value);
    public void PatchInt32(int sourceOffset, int value) => WriteInt32BigEndian(At(sourceOffset, 4), value);
    public void PatchUInt32(int sourceOffset, uint value) => WriteUInt32BigEndian(At(sourceOffset, 4), value);
    public void PatchUInt16(int sourceOffset, ushort value) => WriteUInt16BigEndian(At(sourceOffset, 2), value);

    private Span<byte> At(int offset, int count)
    {
        if (offset < 0 || count > PatchPosition - offset)
            throw new ArgumentOutOfRangeException(nameof(offset), "Source patch lies outside the emitted tape.");
        return tape.GetBuffer().AsSpan(offset, count);
    }

    public int ReserveSource(int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        var start = PatchPosition;
        tape.SetLength(checked(start + byteCount));
        tape.Position = tape.Length;
        return start;
    }

    public void PushTempScope() => marks.Push(cursors[Temp]);
    public void PopTempScope() => cursors[Temp] = marks.TryPop(out int prior)
        ? prior : throw new InvalidOperationException("TEMP scope stack is empty.");

    private void CheckDepth()
    {
        if (marks.Count > 0) throw new InvalidOperationException("TEMP scope stack is not balanced.");
    }

    private static void Validate(int alignment)
    {
        if (!BitOperations.IsPow2(alignment)) throw new ArgumentOutOfRangeException(nameof(alignment));
    }

    private static int Round(int value, int step) => checked((int)((value + (long)step - 1) & -(long)step));

    public XBlockAddress Allocate(Block block, int byteCount, int alignment)
    {
        int blockIndex = (int)block;
        if (blockIndex < 0 || blockIndex >= cursors.Length) throw new ArgumentOutOfRangeException(nameof(block));
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        Validate(alignment);
        if (blockIndex == Temp && marks.Count == 0)
            throw new InvalidOperationException("TEMP allocations require an active lifetime scope.");

        const int limit = (1 << 28) - 1;
        int start = Round(cursors[blockIndex], alignment);
        int next = checked(start + byteCount);
        if (start >= limit || next > limit)
            throw new OverflowException($"{block} allocation exceeds the packed-pointer block range.");
        extents[blockIndex] = Math.Max((uint)next, extents[blockIndex]);
        cursors[blockIndex] = next;
        return new(block, start);
    }

    public uint[] GetBlockSizes()
    {
        CheckDepth();
        var sizes = (uint[])extents.Clone();
        // The loader also needs the asset-list header and a spare vertex page.
        sizes[Temp] += 16;
        sizes[(int)Block.VERTEX] += 4096;
        return sizes;
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> CompletePadded(int alignment)
    {
        CheckDepth();
        Validate(alignment);
        int padding = Round(SourceLength, alignment) - SourceLength;
        ReserveSource(padding);
        var writable = tape.GetBuffer().AsMemory(0, PatchPosition);
        var segments = new List<ReadOnlyMemory<byte>>(checked(2 * payloads.Count + 1));
        int cursor = 0;
        foreach (var (position, bytes) in payloads)
        {
            if (position > cursor) segments.Add(writable[cursor..position]);
            segments.Add(bytes);
            cursor = position;
        }
        if (cursor < writable.Length) segments.Add(writable[cursor..]);
        return segments;
    }
}

internal sealed class LinkEmissionContext
{
    private readonly LinkStorageEmissionState session;
    private readonly Resolver resolve;

    public LinkEmissionContext(LinkStorageEmissionState state, Resolver emitDependency)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(emitDependency);
        (session, resolve) = (state, emitDependency);
    }

    public void EmitProviderRoot(LinkStorageSymbol root) => session.EmitProviderRoot(root, resolve);
}

internal sealed class LinkStorageEmissionState
{
    public ZoneEmissionWriter Output { get; }
    private readonly IReadOnlyDictionary<ScriptStringValue, ushort> strings;
    private readonly Dictionary<LinkStorageSymbol, (XBlockAddress Start, int? Tape)> bodies = new();
    private readonly Dictionary<LinkAliasCellSymbol, XBlockAddress> aliases = new();
    private readonly List<LinkStorageSymbol> temporary = [];
    private readonly Stack<int> scopes = new();

    public LinkStorageEmissionState(ZoneEmissionWriter output, IReadOnlyDictionary<ScriptStringValue, ushort> scriptStringIndices)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(scriptStringIndices);
        (Output, strings) = (output, scriptStringIndices);
    }

    public void EmitDetached(LinkStorageSymbol storage, string fieldPath)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        if (bodies.ContainsKey(storage)) throw new InvalidDataException($"{fieldPath} was materialized more than once.");
        Place(storage, null);
    }

    public void PushTempScope()
    {
        Output.PushTempScope();
        scopes.Push(temporary.Count);
    }

    public void PopTempScope()
    {
        if (!scopes.TryPop(out var first)) throw new InvalidOperationException("Link storage TEMP scope stack is empty.");
        for (int i = first; i < temporary.Count; i++) bodies.Remove(temporary[i]);
        temporary.RemoveRange(first, temporary.Count - first);
        Output.PopTempScope();
    }

    public void EmitProviderRoot(LinkStorageSymbol root, Resolver emitDependency)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(emitDependency);
        if (root.Definition.Block is not Block.TEMP)
            throw new InvalidDataException("Provider plan roots must materialize in the TEMP block.");
        PushTempScope();
        try
        {
            if (bodies.ContainsKey(root)) throw new InvalidDataException("A provider body was materialized more than once.");
            Place(root, emitDependency);
        }
        finally { PopTempScope(); }
    }

    private static XBlockAddress Shift(XBlockAddress start, int distance) =>
        new(start.BlockType, checked(start.Offset + distance));

    private (XBlockAddress Address, int Position) Locate(LinkStorageCell source, int size = 4)
    {
        if (!bodies.TryGetValue(source.Owner, out var body))
            throw new InvalidDataException("A relocation source storage has not been materialized.");
        int baseOffset = body.Tape ?? throw new InvalidDataException("A source-free allocation cannot own a serialized relocation cell.");
        int sourceOffset = source.Offset;
        if (sourceOffset < 0 || size > source.Owner.Definition.ByteLength - sourceOffset)
            throw new InvalidDataException("A relocation cell lies outside its source storage.");
        return (Shift(body.Start, sourceOffset), checked(baseOffset + sourceOffset));
    }

    private XBlockAddress Place(LinkStorageSymbol symbol, Resolver? resolve, int? alignment = null)
    {
        var body = symbol.Definition;
        var start = Output.Allocate(body.Block, body.ByteLength, alignment ?? body.Alignment);
        int? tape = null;
        if (body.Kind == LinkMaterializationKind.SourceBytes)
        {
            tape = Output.WriteTemplate(body);
        }
        else if (!Enum.IsDefined(body.Kind))
            throw new InvalidDataException($"Unsupported storage materialization kind {body.Kind}.");

        // Publish before visiting children so back-references can bind.
        if (!bodies.TryAdd(symbol, (start, tape)))
            throw new InvalidDataException("One storage identity selected competing materializations.");
        if (body.Block == Block.TEMP)
        {
            if (scopes.Count == 0) throw new InvalidOperationException("TEMP storage has no active lifetime scope.");
            temporary.Add(symbol);
        }

        foreach (var step in body.Operations)
        {
            switch (step)
            {
                case DependencyOnlyLinkOperation:
                    break;
                case MaterializeStorageLinkOperation materialize:
                    if (bodies.ContainsKey(materialize.Storage))
                        throw new InvalidDataException($"{materialize.FieldPath} selected a second physical materialization.");
                    Place(materialize.Storage, resolve);
                    break;
                case ScriptStringLinkOperation scriptString:
                    int slot = Locate(scriptString.Cell, 2).Position;
                    if (!strings.TryGetValue(new(scriptString.Text), out var id))
                        throw new InvalidDataException($"{scriptString.FieldPath} value is absent from the rebuilt script-string table.");
                    Output.PatchUInt16(slot, id);
                    break;
                case ProviderLinkOperation provider:
                    if (resolve == null) throw new InvalidDataException($"{provider.Dependency.FieldPath} has no provider resolver.");
                    var (address, offset) = Locate(provider.Cell);
                    resolve(provider.Dependency, address, offset);
                    break;
                case AliasCellStorageLinkOperation alias:
                    BindAlias(alias, resolve);
                    break;
                case PresenceStorageLinkOperation presence:
                    Point(presence.Cell, presence.Target, presence.FieldPath, true, true);
                    break;
                case XStringLinkOperation xstring:
                    Point(xstring.Cell, xstring.Target, xstring.FieldPath, xstring.CanMaterializeRoot);
                    break;
                case DirectStorageLinkOperation direct:
                    bool fallback = direct.StandaloneValue != null && !bodies.ContainsKey(direct.Target.Storage);
                    var view = fallback ? LinkStorageView.Whole(direct.StandaloneValue!) : direct.Target;
                    var actual = Point(direct.Cell, view, direct.FieldPath, fallback || direct.CanMaterializeRoot);
                    int required = direct.RequiredAddressAlignment;
                    if (required > 1 && actual.Offset % required != 0)
                        throw new InvalidDataException($"{direct.FieldPath} at {actual} requires {required}-byte alignment. Reorder preceding assets to align the payload.");
                    break;
                default:
                    throw new InvalidDataException($"Unsupported link operation {step.GetType().Name}.");
            }
        }
        return start;

        XBlockAddress Point(LinkStorageCell owner, LinkStorageView view, string path, bool inline, bool unique = false)
        {
            int patch = Locate(owner).Position;
            if (!bodies.TryGetValue(view.Storage, out var existing))
            {
                CheckRoot(view, path, inline);
                Output.PatchInt32(patch, -1);
                return Place(view.Storage, resolve, unique ? null : view.InlineAlignment);
            }
            if (unique) throw new InvalidDataException($"{path} is presence/unique storage and cannot reuse an earlier body.");
            if (view.CompositeRange is { } range) CheckRange(range, path);
            var pointer = Shift(existing.Start, view.Addend);
            Output.PatchInt32(patch, XPointerCodec.Encode(pointer));
            return pointer;
        }
    }

    private static void CheckRoot(LinkStorageView view, string path, bool inline)
    {
        if (!inline || view.Addend != 0 || view.Storage.Definition.ByteLength != view.Length)
            throw new InvalidDataException($"{path} reaches unpublished interior storage and has no loader-safe full-root materializer.");
    }

    private void CheckRange(LinkStorageRange range, string path)
    {
        int total = 0;
        XBlockAddress? next = null;
        for (int i = 0; i < range.Segments.Count; i++)
        {
            var part = range.Segments[i];
            if (!bodies.TryGetValue(part.Storage, out var found))
                throw new InvalidDataException($"{path} composite direct range segment {i} has not been materialized.");
            var begin = Shift(found.Start, part.Addend);
            if (next is {} previousEnd && previousEnd != begin)
                throw new InvalidDataException($"{path} composite direct range segment {i} is not adjacent to its predecessor.");
            next = Shift(begin, part.Length);
            total = checked(total + part.Length);
        }
        if (total != range.ByteLength) throw new InvalidDataException($"{path} composite direct range has inconsistent coverage.");
    }

    private void BindAlias(AliasCellStorageLinkOperation link, Resolver? resolve)
    {
        var (cell, patch) = Locate(link.Cell);
        var key = link.AliasCell;
        if (aliases.TryGetValue(key, out var earlier))
        {
            Output.PatchInt32(patch, XPointerCodec.Encode(earlier));
            return;
        }
        CheckRoot(key.Target, link.FieldPath, true);
        var child = key.Target.Storage;
        if (bodies.ContainsKey(child))
            throw new InvalidDataException($"{link.FieldPath} cannot publish an already-materialized direct body as a new alias cell.");

        bool transient = cell.BlockType == Block.TEMP;
        aliases.Add(key, transient ? Output.Allocate(Block.LARGE, 4, 4) : cell);
        Output.PatchInt32(patch, transient ? -2 : -1);
        Place(child, resolve);
        if (link.FirstPublicationMaterialization is {} extra) Place(extra, resolve);
    }
}
