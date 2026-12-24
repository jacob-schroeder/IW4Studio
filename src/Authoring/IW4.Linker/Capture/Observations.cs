using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Plans;
using IW4.Loaders.Database;

namespace IW4.Linker;

// Mutable capture-time address index. TEMP rewind starts a new lifetime even
// when the same physical address is reused.
public sealed partial class ZoneObjectCapture
{
    private readonly record struct Location(XBlockAddress Address, long Lifetime)
    {
        public override string ToString() => $"{Address}@{Lifetime}";
    }

    private sealed class Epoch(long id, long start, Epoch? parent)
    {
        public long Id => id;
        public long Start => start;
        public Epoch? Parent => parent;
        public long End = long.MaxValue;
    }

    // Positive ranges belong to one block lifetime and advance monotonically.
    private sealed class Region(AllocationEvent record)
    {
        public AllocationEvent Record = record;
        public int Offset => Record.DestinationOffset;
        public int Length => Record.Length;
        public AllocationSymbol Symbol = null!;
        public XStringSymbol? Text;
    }

    private sealed record Binding(Location Position, int Alignment)
    {
        public Location? Staged;
    }

    private sealed record View(XBlockAddress Address, int Size, long Epoch, CaptureOccurrence? Reserved)
    {
        public Region? Owner;
        public BoundarySymbol? Boundary;
    }

    private sealed record Registration(CaptureOccurrence Id, long Incoming, long Active, Location Cell);

    private sealed class Read(CaptureOccurrence id, int? offset, Location? cell, int raw, XPointerResolutionMode mode, long epoch)
    {
        public CaptureOccurrence Id => id;
        public int? Offset => offset;
        public Location? Cell => cell;
        public int Raw => raw;
        public PointerType Kind => XPointerCodec.GetType(raw);
        public XPointerResolutionMode Mode => mode;
        public long Epoch => epoch;
        public Binding? Pending;
        public View? Checked;
        public Region? Body;
        public Location? Insert;
        public Registration? Provider;
        public LocalAssetProviderSymbol? Local;
    }

    public long RootEpoch => 1;
    private readonly ReadOnlyMemory<byte> tape;
    private readonly XFile layout;
    private readonly List<Epoch> epochs = [new(1, 0, null)];
    private readonly Dictionary<(XFileBlockType, long), List<Region>> ranges = [];
    private readonly Dictionary<Location, Region?> starts = [];
    private readonly Dictionary<Location, Read?> pending = [];
    private readonly List<Location> inserts = [];
    private readonly Dictionary<CaptureOccurrence, Region> regions = [];
    private readonly Dictionary<CaptureOccurrence, Read> reads = [];
    private readonly List<(CaptureOccurrence Id, Region Region)> texts = [];
    private readonly List<Read> providers = [];
    private Epoch current;
    private long sequence;
    private bool finished;

    public ZoneObjectCapture(ReadOnlySpan<byte> decodedTape, XFile declaredLayout)
        : this(decodedTape.ToArray().AsMemory(), declaredLayout) { }

    internal ZoneObjectCapture(ZoneObjectObservation observation) : this(observation.DecodedTape, observation.Layout)
    {
        int allocations = 0, pointers = 0;
        foreach (var fact in observation.Events)
        {
            if (fact is ZoneMaterialized) allocations++;
            else if (fact is ZonePointerRead) pointers++;
        }
        regions.EnsureCapacity(allocations);
        starts.EnsureCapacity(allocations);
        reads.EnsureCapacity(pointers);
    }

    private ZoneObjectCapture(ReadOnlyMemory<byte> data, XFile file)
    {
        tape = data;
        layout = new(file.Size, file.ExternalSize, file.BlockSizes);
        current = epochs[0];
    }

    private static Location Locate(XBlockAddress address, long epoch) =>
        new(address, address.BlockType == XFileBlockType.TEMP ? epoch : 1);

    private void Writable()
    {
        if (finished) throw new InvalidOperationException("Zone-object capture is already frozen.");
    }

    private CaptureOccurrence Issue() => CaptureOccurrence.Create(checked(++sequence));

    private Read Pointer(CaptureOccurrence id) => reads.GetValueOrDefault(id) ??
        throw new InvalidDataException($"Pointer occurrence {id.Value} was not recorded.");

    public long EnterTempEpoch()
    {
        Writable();
        current = new(epochs.Count + 1L, checked(sequence + 1), current);
        epochs.Add(current);
        return current.Id;
    }

    public void RetireTempEpoch(long epoch)
    {
        Writable();
        if (current.Id != epoch || current.Parent == null)
            throw new InvalidDataException("TEMP lifetime stack is unbalanced.");
        current.End = checked(sequence + 1);
        current = current.Parent;
    }

    private void CheckEpoch(XBlockAddress address, long epoch, bool target)
    {
        if (address.BlockType == XFileBlockType.TEMP)
        {
            if (epoch > epochs.Count || epochs[(int)(epoch - 1)].End != long.MaxValue)
                throw new InvalidDataException(target ?
                    "TEMP target validation was recorded outside its active lifetime." :
                    "TEMP materialization was recorded outside its active lifetime.");
        }
        else if (epoch != RootEpoch)
            throw new InvalidDataException(target ?
                "A non-TEMP target validation cannot carry a TEMP lifetime identity." :
                "A non-TEMP allocation cannot carry a TEMP lifetime identity.");
    }

    private static bool Aligned(int offset, int alignment) => alignment == 0 || (alignment > 0 && offset % alignment == 0);

    public CaptureOccurrence RecordMaterialization(int? decodedOffset, int length, XBlockAddress destination,
        int alignment, MaterializationKind kind, long tempEpoch)
    {
        Writable();
        int pos = destination.Offset;
        if (length < 0 || pos < 0 || tempEpoch < 1 || alignment < 0)
            throw new InvalidDataException("Invalid materialization capture coordinates.");
        if (decodedOffset == null && kind is MaterializationKind.CString or MaterializationKind.StreamCopy)
            throw new InvalidDataException($"{kind} materialization requires a decoded source coordinate.");
        CheckEpoch(destination, tempEpoch, false);
        if (!Aligned(pos, alignment))
            throw new InvalidDataException("Materialization destination does not satisfy its recorded alignment.");
        if (decodedOffset < 0 || decodedOffset > tape.Length - length)
            throw new InvalidDataException("Materialization source range lies outside the decoded tape.");

        var id = Issue();
        var key = Locate(destination, tempEpoch);
        var region = new Region(new AllocationEvent(id, decodedOffset, length, destination.BlockType, pos, alignment, kind, tempEpoch));
        if (length != 0)
        {
            var group = (destination.BlockType, tempEpoch);
            if (!ranges.TryGetValue(group, out var list)) ranges.Add(group, list = []);
            if (list.Count != 0 && (long)list[^1].Offset + list[^1].Length > pos)
                throw new InvalidDataException($"Materialization {key} overlaps or precedes another positive range in the same block lifetime.");
            list.Add(region);
        }
        if (!starts.TryAdd(key, region)) starts[key] = null;
        if (!regions.TryAdd(id, region))
            throw new InvalidDataException("A materialization occurrence was recorded more than once.");
        latest = key;
        lastKind = kind;
        if (pending.TryGetValue(key, out var source))
        {
            if (source == null)
                throw new InvalidDataException($"Materialization {key} has more than one pending inline source occurrence.");
            var binding = source.Pending!;
            if (binding.Alignment > alignment) region.Record = region.Record with { Alignment = binding.Alignment };
            source.Body = region;
            source.Insert = binding.Staged;
            pending.Remove(key);
        }
        return id;
    }

    private Location? latest;
    private MaterializationKind lastKind;

    public void RecordInsertPointerCell(XBlockAddress cellAddress, long tempEpoch)
    {
        Writable();
        var key = Locate(cellAddress, tempEpoch);
        if (latest != key || lastKind != MaterializationKind.InsertCell)
            throw new InvalidDataException("An insert pointer cell must be materialized before it is staged for a source pointer.");
        inserts.Add(key);
    }

    public CaptureOccurrence RecordPointer(int? tapeOffset, XBlockAddress? cellAddress, int raw,
        XPointerResolutionMode resolutionMode, long temporalEpoch, long cellTempEpoch)
    {
        Writable();
        if (Math.Min(temporalEpoch, cellTempEpoch) <= 0)
            throw new InvalidDataException("Pointer capture has an invalid TEMP epoch.");
        if (!tapeOffset.HasValue && !cellAddress.HasValue)
            throw new InvalidDataException("A serialized pointer read has neither destination nor tape coordinate.");
        var id = Issue();
        Location? key = cellAddress.HasValue ? Locate(cellAddress.Value, cellTempEpoch) : null;
        if (!reads.TryAdd(id, new(id, tapeOffset, key, raw, resolutionMode, temporalEpoch)))
            throw new InvalidDataException("A pointer occurrence was recorded more than once.");
        return id;
    }

    private Location? PopCell()
    {
        if (inserts.Count == 0) return null;
        if (inserts.Count != 1)
            throw new InvalidDataException("Insert pointer has multiple plausible staged durable LARGE cells.");
        var cell = inserts[0];
        inserts.Clear();
        return cell;
    }

    public void BindInlineTarget(CaptureOccurrence pointerOccurrence, XBlockAddress targetAddress,
        int alignment, long targetTempEpoch)
    {
        Writable();
        var read = Pointer(pointerOccurrence);
        bool inserting = read.Kind == PointerType.Insert;
        if (!inserting && read.Kind != PointerType.Inline)
            throw new InvalidDataException($"Pointer occurrence {read.Id.Value} is not an inline/insert source sentinel.");
        if (!Aligned(targetAddress.Offset, alignment))
            throw new InvalidDataException("Inline target does not satisfy its requested alignment.");
        var key = Locate(targetAddress, targetTempEpoch);
        if (read.Pending is { } old)
        {
            if (alignment != old.Alignment || key != old.Position)
                throw new InvalidDataException($"Pointer occurrence {read.Id.Value} was bound to incompatible inline targets.");
            if (inserting)
                old.Staged ??= PopCell() ?? throw new InvalidDataException("Insert pointer has no staged durable LARGE cell.");
        }
        else
        {
            read.Pending = new(key, alignment) { Staged = inserting ? PopCell() : null };
            if (!pending.TryAdd(key, read)) pending[key] = null;
        }
    }

    public void BindValidatedTarget(CaptureOccurrence pointerOccurrence, XBlockAddress address, int byteCount, long targetTempEpoch)
    {
        Writable();
        if (targetTempEpoch < 1 || byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        CheckEpoch(address, targetTempEpoch, true);
        var read = Pointer(pointerOccurrence);
        if (read.Checked is { } previous && (previous.Size != byteCount || previous.Address != address))
            throw new InvalidDataException($"Pointer occurrence {read.Id.Value} was validated against incompatible target ranges.");
        read.Checked ??= new(address, byteCount, targetTempEpoch, byteCount == 0 ? Issue() : null);
    }

    public void MarkXString(CaptureOccurrence allocationOccurrence)
    {
        Writable();
        if (!regions.TryGetValue(allocationOccurrence, out var region))
            throw new InvalidDataException($"XString materialization occurrence {allocationOccurrence.Value} was not recorded.");
        if (region.Record.Kind != MaterializationKind.CString)
            throw new InvalidDataException($"XString occurrence {allocationOccurrence.Value} does not identify a CString materialization.");
        texts.Add((Issue(), region));
    }

    public CaptureOccurrence RecordProviderRegistration(CaptureOccurrence sourcePointer, XBlockAddress expectedMaterialization,
        long incomingProviderIdentity, long activeProviderIdentity, XBlockAddress? insertProviderCell)
    {
        Writable();
        if (Math.Min(incomingProviderIdentity, activeProviderIdentity) < 1)
            throw new InvalidDataException("Provider registration has an invalid correlation identity.");
        var read = Pointer(sourcePointer);
        if (read.Body == null)
            throw new InvalidDataException("Provider registration source was not bound to its provider body.");
        var body = read.Body.Record;
        if (expectedMaterialization != new XBlockAddress(body.DestinationBlock, body.DestinationOffset))
            throw new InvalidDataException("Provider registration incoming staging address does not match its source pointer's bound materialization.");
        if (read.Cell is not Location cell)
            throw new InvalidDataException("Provider registration source has no concrete serialized pointer cell.");
        if (read.Provider != null)
            throw new InvalidDataException("A serialized provider source pointer was registered more than once.");
        if (read.Kind == PointerType.Insert)
        {
            if (!insertProviderCell.HasValue)
                throw new InvalidDataException("An insert provider registration has no durable LARGE cell.");
            cell = Locate(insertProviderCell.Value, RootEpoch);
            if (read.Insert != cell)
                throw new InvalidDataException("Provider registration does not match the insert cell bound to its source pointer.");
        }
        else if (insertProviderCell.HasValue)
            throw new InvalidDataException("A non-insert provider registration cannot claim a durable insert cell.");

        var id = Issue();
        read.Provider = new(id, incomingProviderIdentity, activeProviderIdentity, cell);
        providers.Add(read);
        return id;
    }
}
