using IW4.Game.Assets;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Pointers;

namespace IW4.Loaders.Database;

// Capture the serialized provider source before body loading, since TEMP reuse can overwrite its source
// address.
public readonly record struct ProviderRegistrationOccurrence(XBlockAddress SourcePointerCell, long SourceEpoch,
    XBlockAddress? InsertProviderCell)
{
    // Registration can finish after the source TEMP epoch has retired.
    internal long CapturedPointerId { get; init; }
}

public enum ZoneMaterializationKind { StreamCopy, CString, RuntimeZeroFill, VirtualReservation, InsertCell }

public abstract record ZoneObjectObservationEvent;
public sealed record TempEpochEntered(long Epoch) : ZoneObjectObservationEvent;
public sealed record TempEpochRetired(long Epoch) : ZoneObjectObservationEvent;
public sealed record ZoneMaterialized(long Id, int? DecodedOffset, int Length,
    XBlockAddress Destination, int Alignment, ZoneMaterializationKind Kind, long TempEpoch) : ZoneObjectObservationEvent;
public sealed record ZoneXStringMarked(long MaterializationId) : ZoneObjectObservationEvent;
public sealed record ZonePointerRead(long Id, int? DecodedOffset, XBlockAddress? Cell,
    int Raw, XPointerResolutionMode ResolutionMode, long TemporalEpoch, long CellTempEpoch) : ZoneObjectObservationEvent;
public sealed record ZoneInlineTargetBound(long PointerId, XBlockAddress Target,
    int Alignment, long TargetTempEpoch) : ZoneObjectObservationEvent;
public sealed record ZoneValidatedTargetBound(long PointerId, XBlockAddress Target,
    int Length, long TargetTempEpoch) : ZoneObjectObservationEvent;
public sealed record ZoneInsertCellStaged(XBlockAddress Cell, long TempEpoch) : ZoneObjectObservationEvent;
public sealed record ZoneProviderRegistered(long PointerId, XBlockAddress Materialization, long IncomingIdentity,
    long ActiveIdentity, XBlockAddress? InsertCell, BaseAsset Provider) : ZoneObjectObservationEvent;

public sealed class ZoneObjectObservation
{
    public ReadOnlyMemory<byte> DecodedTape { get; }
    public XFile Layout { get; }
    public IReadOnlyList<ZoneObjectObservationEvent> Events { get; }

    internal ZoneObjectObservation(ReadOnlyMemory<byte> decodedTape, XFile layout,
        List<ZoneObjectObservationEvent> events)
    {
        DecodedTape = decodedTape;
        Layout = new(layout.Size, layout.ExternalSize, layout.BlockSizes);
        Events = events.AsReadOnly();
    }
}

internal sealed class ZoneObjectObservationBuilder(ReadOnlyMemory<byte> tape, XFile layout)
{
    readonly XFile origin = new(layout.Size, layout.ExternalSize, layout.BlockSizes);
    List<ZoneObjectObservationEvent>? log = [];
    readonly Dictionary<long, ZoneInlineTargetBound?> inlinePointers = [];
    long lastEpoch = 1, sequence;

    List<ZoneObjectObservationEvent> Log => log ??
        throw new InvalidOperationException("Zone-object observations are already frozen.");

    public long EnterTempEpoch()
    {
        var events = Log;
        long id = checked(++lastEpoch);
        events.Add(new TempEpochEntered(id));
        return id;
    }

    public void RetireTempEpoch(long epoch) => Log.Add(new TempEpochRetired(epoch));

    public long RecordMaterialization(int? decodedOffset, int length, XBlockAddress destination,
        int alignment, ZoneMaterializationKind kind, long tempEpoch)
    {
        Log.Add(new ZoneMaterialized(checked(++sequence), decodedOffset, length, destination, alignment, kind, tempEpoch));
        return sequence;
    }

    public long RecordPointer(int? decodedOffset, XBlockAddress? cell, int raw, XPointerResolutionMode mode,
        long temporalEpoch, long cellTempEpoch)
    {
        Log.Add(new ZonePointerRead(checked(++sequence), decodedOffset, cell, raw, mode, temporalEpoch, cellTempEpoch));
        if (XPointerCodec.GetType(raw) is PointerType.Insert or PointerType.Inline)
            inlinePointers.Add(sequence, null);
        return sequence;
    }

    public void RecordInsertPointerCell(XBlockAddress cell, long tempEpoch) =>
        Log.Add(new ZoneInsertCellStaged(cell, tempEpoch));

    public void BindInlineTarget(long pointerId, XBlockAddress target, int alignment, long targetTempEpoch)
    {
        var events = Log;
        if (!inlinePointers.TryGetValue(pointerId, out var existing))
            throw new InvalidDataException($"Pointer observation {pointerId} is not an inline/insert source sentinel.");
        if (alignment < 0 || alignment != 0 && target.Offset % alignment != 0)
            throw new InvalidDataException("Inline target does not satisfy its requested alignment.");
        var edge = new ZoneInlineTargetBound(pointerId, target, alignment, targetTempEpoch);
        if (existing is not null && existing != edge)
            throw new InvalidDataException($"Pointer observation {pointerId} was bound to incompatible inline targets.");
        inlinePointers[pointerId] = edge;
        events.Add(edge);
    }

    public void BindValidatedTarget(long pointerId, XBlockAddress target, int length, long targetTempEpoch) =>
        Log.Add(new ZoneValidatedTargetBound(pointerId, target, length, targetTempEpoch));

    public void MarkXString(long materializationId) => Log.Add(new ZoneXStringMarked(materializationId));

    public void RecordProviderRegistration(long pointerId, XBlockAddress materialization,
        long incomingIdentity, long activeIdentity, XBlockAddress? insertCell, BaseAsset provider)
    {
        var events = Log;
        ArgumentNullException.ThrowIfNull(provider);
        events.Add(new ZoneProviderRegistered(pointerId, materialization, incomingIdentity, activeIdentity, insertCell, provider));
    }

    public ZoneObjectObservation Freeze()
    {
        var entries = Log;
        log = null;
        return new(tape, origin, entries);
    }
}

// Stream-bound pointer writes are observed here so manual loaders and pointer helpers share the same
// capture boundary.
internal sealed class ZoneObjectCaptureBridge(ReadOnlyMemory<byte> decodedTape, XFile layout)
{
    readonly ZoneObjectObservationBuilder journal = new(decodedTape, layout);
    readonly Dictionary<XBlockAddress, long> sources = [];
    // A retired TEMP address can be reused. Keep its lookup table only while its epoch is active.
    readonly Stack<(long Epoch, Dictionary<XBlockAddress, long> Sources)> tempScopes = new([(1, [])]);
    readonly HashSet<BaseAsset> providers = new(ReferenceEqualityComparer.Instance);
    bool finished;

    public long CurrentTempEpoch => tempScopes.Peek().Epoch;
    long Lifetime(XBlockAddress location) => location.BlockType == XFileBlockType.TEMP ? CurrentTempEpoch : 1;

    public void Push(XFileBlockType block)
    {
        if (block == XFileBlockType.TEMP)
            tempScopes.Push((journal.EnterTempEpoch(), []));
    }

    public void Pop(XFileBlockType block, long restoredEpoch)
    {
        if (block != XFileBlockType.TEMP) return;
        if (tempScopes.Count < 2)
            throw new InvalidDataException("TEMP capture bridge lifetime stack is unbalanced.");
        journal.RetireTempEpoch(tempScopes.Pop().Epoch);
        if (restoredEpoch != CurrentTempEpoch)
            throw new InvalidDataException("TEMP capture bridge restored the wrong parent lifetime.");
    }

    public long RecordLoad(FastFileCursor cursor, int sourceOffset, int length, XBlockAddress destination,
        int alignment, ZoneMaterializationKind kind) => journal.RecordMaterialization(
            cursor.DecodedTapeOffsetAt(sourceOffset), length, destination, alignment, kind, Lifetime(destination));

    public long RecordDestination(int length, XBlockAddress destination, int alignment, ZoneMaterializationKind kind) =>
        journal.RecordMaterialization(null, length, destination, alignment, kind, Lifetime(destination));

    public void RecordInsertPointerCell(XBlockAddress cell) => journal.RecordInsertPointerCell(cell, Lifetime(cell));

    public long RecordPointer(FastFileCursor cursor, int cellOffset, XBlockAddress? cellAddress,
        int raw, XPointerResolutionMode mode)
    {
        long epoch = cellAddress is { } address ? Lifetime(address) : CurrentTempEpoch;
        var id = journal.RecordPointer(cursor.DecodedTapeOffsetAt(cellOffset), cellAddress, raw, mode, CurrentTempEpoch, epoch);
        if (cellAddress is { } location && !SourceIndex(location).TryAdd(location, id))
            throw new InvalidDataException($"Serialized pointer cell {location} was captured more than once in one TEMP lifetime.");
        return id;
    }

    Dictionary<XBlockAddress, long> SourceIndex(XBlockAddress cell) =>
        cell.BlockType == XFileBlockType.TEMP ? tempScopes.Peek().Sources : sources;

    long Identify(XBlockAddress? cell, XPointerReadHandle? handle)
    {
        if (cell is not { } address)
            return handle?.Occurrence ?? throw new InvalidDataException(
                "A tape-only pointer source requires its exact pointer-read handle for target binding.");
        long id = 0;
        if (address.BlockType != XFileBlockType.TEMP)
            sources.TryGetValue(address, out id);
        else
        {
            foreach (var scope in tempScopes)
            {
                if (!scope.Sources.TryGetValue(address, out long found)) continue;
                if (id != 0) { id = 0; break; }
                id = found;
            }
        }
        if (id == 0)
            throw new InvalidDataException($"Pointer cell {address} has no unique captured source occurrence in its active lifetime.");
        if (handle is { } expected && expected.Occurrence != id)
            throw new InvalidDataException("Pointer read handle does not match its serialized source cell.");
        return id;
    }

    public void BindInlineTarget(XBlockAddress? cell, XBlockAddress target, int alignment = 0,
        XPointerReadHandle? sourceHandle = null) =>
        journal.BindInlineTarget(Identify(cell, sourceHandle), target, alignment, Lifetime(target));

    public void BindValidatedTarget(XPointerReference pointer, XBlockAddress address, int byteCount,
        XPointerReadHandle? sourceHandle = null) =>
        journal.BindValidatedTarget(Identify(pointer.CellAddress, sourceHandle), address, byteCount, Lifetime(address));

    public void ObservePointerCellWrite(XBlockAddress cell, int value, int pendingAlignment)
    {
        if (XPointerCodec.GetType(value) != PointerType.Offset ||
            !XPointerCodec.TryDecodeBlockAddress(value, out var target)) return;

        bool TryBind(Dictionary<XBlockAddress, long> index)
        {
            if (!index.TryGetValue(cell, out long id)) return false;
            try
            {
                journal.BindInlineTarget(id, target, pendingAlignment, Lifetime(target));
                return true;
            }
            // A later patch can write a runtime address over an already bound pointer.
            catch (InvalidDataException) { return false; }
        }

        if (cell.BlockType != XFileBlockType.TEMP)
        {
            TryBind(sources);
            return;
        }
        foreach (var scope in tempScopes)
            if (TryBind(scope.Sources)) break;
    }

    public void MarkXString(CStringMaterializationHandle handle) => journal.MarkXString(handle.Occurrence);

    public ProviderRegistrationOccurrence CreateProviderRegistrationOccurrence(XBlockAddress sourceCell,
        XBlockAddress? insertProviderCell)
    {
        long epoch = Lifetime(sourceCell);
        if (!SourceIndex(sourceCell).TryGetValue(sourceCell, out long id))
            throw new InvalidDataException($"Pointer cell {sourceCell} has no captured source occurrence in TEMP epoch {epoch}.");
        return new(sourceCell, epoch, insertProviderCell) { CapturedPointerId = id };
    }

    public void RecordProvider(ProviderRegistrationOccurrence providerRegistration, XBlockAddress materialization,
        long incomingProviderIdentity, long activeProviderIdentity, BaseAsset provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var (cell, epoch, insert) = providerRegistration;
        long id = providerRegistration.CapturedPointerId;
        if (id == 0)
            throw new InvalidDataException($"Pointer cell {cell} has no captured source occurrence in TEMP epoch {epoch}.");
        journal.RecordProviderRegistration(id, materialization, incomingProviderIdentity, activeProviderIdentity, insert, provider);
        if (!providers.Add(provider))
            throw new InvalidDataException("One provider object was registered by more than one captured source occurrence.");
    }

    public ZoneObjectObservation Freeze()
    {
        if (finished) throw new InvalidOperationException("Zone-object capture was frozen more than once.");
        finished = true;
        return journal.Freeze();
    }
}
