using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IW4.Game.Assets;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Plans;
using IW4.Loaders.Database;

namespace IW4.Linker.Capture;

// Each load event gets its own identity so two uses of a TEMP address remain distinguishable.
public static class ZoneObjectObservationTranslator
{
    private static readonly ConditionalWeakTable<ZoneObjectObservation, ZoneObjectImportCache> cache = new();

    public static ZoneObjectImport Translate(ZoneObjectObservation observation) =>
        cache.GetValue(observation, static _ => new ZoneObjectImportCache()).GetOrCreate(observation, Build);

    private static MaterializationKind Kind(ZoneMaterializationKind value) => value switch
    {
        ZoneMaterializationKind.CString => MaterializationKind.CString,
        ZoneMaterializationKind.InsertCell => MaterializationKind.InsertCell,
        ZoneMaterializationKind.StreamCopy => MaterializationKind.StreamCopy,
        ZoneMaterializationKind.VirtualReservation => MaterializationKind.VirtualReservation,
        ZoneMaterializationKind.RuntimeZeroFill => MaterializationKind.RuntimeZeroFill,
        _ => throw new InvalidDataException("Unknown zone materialization kind.")
    };

    private static ZoneObjectImport Build(ZoneObjectObservation source, LinkAssetImportIdentityScope identityScope)
    {
        var log = new ZoneObjectCapture(source);
        // The loader issues one-based, consecutive IDs for reads and materializations.
        var ids = new CaptureOccurrence[source.Events.Count + 1];
        var roots = new Dictionary<BaseAsset, CaptureOccurrence>(ReferenceEqualityComparer.Instance);
        foreach (var fact in source.Events)
        {
            switch (fact)
            {
                case ZoneMaterialized materialized:
                    ids[materialized.Id] = log.RecordMaterialization(materialized.DecodedOffset,
                        materialized.Length, materialized.Destination, materialized.Alignment, Kind(materialized.Kind), materialized.TempEpoch);
                    break;
                case ZonePointerRead pointerRead:
                    var offset = pointerRead.DecodedOffset;
                    if (pointerRead.Cell is { } address) offset ??= log.FindTapeOffset(address, pointerRead.CellTempEpoch);
                    ids[pointerRead.Id] = log.RecordPointer(offset, pointerRead.Cell, pointerRead.Raw,
                        pointerRead.ResolutionMode, pointerRead.TemporalEpoch, pointerRead.CellTempEpoch);
                    break;
                case ZoneValidatedTargetBound validated:
                    log.BindValidatedTarget(ids[validated.PointerId], validated.Target, validated.Length, validated.TargetTempEpoch);
                    break;
                case ZoneInlineTargetBound inlineTarget:
                    log.BindInlineTarget(ids[inlineTarget.PointerId], inlineTarget.Target,
                        inlineTarget.Alignment, inlineTarget.TargetTempEpoch);
                    break;
                case ZoneInsertCellStaged insertCell:
                    log.RecordInsertPointerCell(insertCell.Cell, insertCell.TempEpoch);
                    break;
                case ZoneXStringMarked marked:
                    log.MarkXString(ids[marked.MaterializationId]);
                    break;
                case ZoneProviderRegistered registered:
                    var registration = log.RecordProviderRegistration(ids[registered.PointerId], registered.Materialization,
                        registered.IncomingIdentity, registered.ActiveIdentity, registered.InsertCell);
                    if (!roots.TryAdd(registered.Provider, registration))
                        throw new InvalidDataException("One provider object was registered by more than one captured source occurrence.");
                    break;
                case TempEpochEntered begin:
                    if (log.EnterTempEpoch() != begin.Epoch)
                        throw new InvalidDataException("TEMP observation epoch differs from its replayed lifetime.");
                    break;
                case TempEpochRetired end:
                    log.RetireTempEpoch(end.Epoch);
                    break;
                default:
                    throw new InvalidDataException("Unknown zone-object observation.");
            }
        }
        var file = log.Freeze();
        return new(file, roots, identityScope);
    }
}

// Physical coordinates are only lookup data for pointer occurrences. They
// never become identities in the canonical link request.
public sealed class ZoneObjectImport : ILinkAssetImportResolver
{
    private sealed class Node
    {
        public readonly List<AllocationSymbol> Edges = [];
        public Dictionary<int, PointerRelocationCandidates>? RootFields;
        public HashSet<AllocationSymbol>? Closure;
    }

    public ZoneObjectFile ObjectFile { get; }
    public LinkAssetImportIdentityScope IdentityScope { get; }

    // The observation owns the finished decoded tape; offsets identify exact
    // source allocation occurrences, including allocations in reused TEMP space.
    internal ReadOnlyMemory<byte>? CapturedSourceBytes(AllocationSymbol symbol)
    {
        AllocationEvent allocation = symbol.Allocation;
        if (allocation.DecodedOffset is not int start || start < 0 ||
            allocation.Length > ObjectFile.DecodedTape.Length - start)
            return null;
        return ObjectFile.DecodedTape.Slice(start, allocation.Length);
    }

    private readonly Dictionary<BaseAsset, LocalAssetProviderSymbol> roots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AllocationSymbol, Node> graph = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AliasCellSymbol, PointerRelocationCandidates> writes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AliasCellSymbol> aliases;
    private readonly Dictionary<CaptureOccurrence, PointerRelocation> events;
    private readonly Dictionary<(XBlockAddress, int, XPointerResolutionMode), PointerRelocationCandidates> fields;
    private readonly Dictionary<(XFileBlockType, long, int), AllocationSymbol> spans;

    private Node GetNode(AllocationSymbol key)
    {
        if (!graph.TryGetValue(key, out var node)) graph.Add(key, node = new Node());
        return node;
    }

    private static void Index<TKey>(Dictionary<TKey, PointerRelocationCandidates> map, TKey key, PointerRelocation value)
        where TKey : notnull =>
        CollectionsMarshal.GetValueRefOrAddDefault(map, key, out _).Add(value);

    internal ZoneObjectImport(ZoneObjectFile objectFile,
        IReadOnlyDictionary<BaseAsset, CaptureOccurrence> providerOccurrences,
        LinkAssetImportIdentityScope identityScope)
    {
        ObjectFile = objectFile ?? throw new ArgumentNullException(nameof(objectFile));
        ArgumentNullException.ThrowIfNull(providerOccurrences);
        IdentityScope = identityScope ?? throw new ArgumentNullException(nameof(identityScope));
        events = new(objectFile.Relocations.Count);
        fields = new(objectFile.Relocations.Count);
        spans = new(objectFile.Allocations.Count);
        var available = objectFile.LocalAssetProviders.ToDictionary(provider => provider.Occurrence);
        foreach (var pair in providerOccurrences)
        {
            if (!available.TryGetValue(pair.Value, out var symbol))
                throw new InvalidDataException($"Provider capture occurrence {pair.Value.Value} has no frozen local-provider symbol.");
            if (!roots.TryAdd(pair.Key, symbol))
                throw new InvalidDataException("A provider object has competing frozen symbols.");
        }
        if (available.Count != roots.Count)
            throw new InvalidDataException("Loader provider occurrences do not cover every frozen local-provider symbol.");
        aliases = new(objectFile.AliasCells, ReferenceEqualityComparer.Instance);
        foreach (var provider in available.Values)
            GetNode(provider.Materialization).RootFields = [];

        foreach (var item in objectFile.Relocations)
        {
            events.Add(item.Occurrence, item);
            if (item.PublicationCell != null) Index(writes, item.PublicationCell.Symbol, item);
            if (item.Source is not AllocationReference src) continue;
            var rec = src.Symbol.Allocation;
            var address = new XBlockAddress(rec.DestinationBlock, checked(rec.DestinationOffset + src.Addend));
            Index(fields, (address, item.CapturedRaw, item.ResolutionMode), item);
            var node = GetNode(src.Symbol);
            if (node.RootFields != null) Index(node.RootFields, src.Addend, item);
            var next = item.Target switch
            {
                AliasCellReference cell => cell.Symbol.Allocation,
                XStringReference text => text.Symbol.Allocation,
                AllocationReference allocation => allocation.Symbol,
                _ => null
            };
            if (next != null) node.Edges.Add(next);
        }

        foreach (var region in objectFile.Allocations)
        {
            var allocation = region.Allocation;
            if (allocation.Length > 0 &&
                !spans.TryAdd((allocation.DestinationBlock, allocation.TempEpoch, allocation.DestinationOffset), region))
                throw new InvalidDataException($"More than one positive allocation begins at {allocation.DestinationBlock}:0x{allocation.DestinationOffset:X} in TEMP epoch {allocation.TempEpoch}.");
        }
    }

    private AllocationSymbol Root(BaseAsset provider, string path)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return roots.TryGetValue(provider, out var symbol) ? symbol.Materialization :
            throw new InvalidDataException($"{path} provider does not belong to this zone capture.");
    }

    private HashSet<AllocationSymbol> Walk(AllocationSymbol root)
    {
        var node = graph[root];
        if (node.Closure != null) return node.Closure;
        var all = new HashSet<AllocationSymbol>(ReferenceEqualityComparer.Instance) { root };
        var todo = new Stack<AllocationSymbol>();
        todo.Push(root);
        while (todo.TryPop(out var symbol))
        {
            if (!graph.TryGetValue(symbol, out var current)) continue;
            foreach (var edge in current.Edges)
                if (all.Add(edge)) todo.Push(edge);
        }
        return node.Closure = all;
    }

    public PointerRelocation ResolvePointer(BaseAsset provider, XPointerReference pointer, string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        if (pointer.CellAddress is not XBlockAddress cell)
            throw new NotSupportedException($"{fieldPath} has no captured pointer-cell occurrence.");
        var allowed = cell.BlockType == XFileBlockType.TEMP ? Walk(Root(provider, fieldPath)) : null;
        return fields.GetValueOrDefault((cell, pointer.Raw, pointer.ResolutionMode))
            .Single(fieldPath, "captured pointer relocation", allowed);
    }

    public PointerRelocation ResolveProviderRootPointer(BaseAsset provider, int rootRelativeOffset, string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        var symbol = Root(provider, fieldPath);
        if (rootRelativeOffset < 0 || rootRelativeOffset > symbol.Allocation.Length - 4)
            throw new InvalidDataException($"{fieldPath} root pointer cell +0x{rootRelativeOffset:X} lies outside its provider body.");
        return graph[symbol].RootFields!.GetValueOrDefault(rootRelativeOffset)
            .Single(fieldPath, "provider-root pointer relocation");
    }

    private PointerRelocation Lookup(PointerRelocation pointer, string path)
    {
        ArgumentNullException.ThrowIfNull(pointer);
        return events.TryGetValue(pointer.Occurrence, out var known) && known == pointer ? known :
            throw new InvalidDataException($"{path} pointer relocation does not belong to this zone capture.");
    }

    public IReadOnlyList<AllocationReference> ResolveDirectStorageRange(PointerRelocation pointer, int byteLength, string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        if (byteLength < 1) throw new ArgumentOutOfRangeException(nameof(byteLength));
        if (Lookup(pointer, fieldPath).Target is not AllocationReference segment)
            throw new InvalidDataException($"{fieldPath} does not target captured direct storage.");
        var first = segment.Symbol.Allocation;
        if (segment.Addend < 0 || segment.Addend >= first.Length)
            throw new InvalidDataException($"{fieldPath} has an invalid captured storage addend.");
        var pieces = new List<AllocationReference>();
        while (true)
        {
            pieces.Add(segment);
            var current = segment.Symbol.Allocation;
            int next = checked(current.DestinationOffset + current.Length);
            byteLength -= current.Length - segment.Addend;
            if (byteLength <= 0) return pieces.AsReadOnly();
            if (!spans.TryGetValue((first.DestinationBlock, first.TempEpoch, next), out var continuation))
                throw new InvalidDataException($"{fieldPath} has 0 contiguous captured segment at {first.DestinationBlock}:0x{next:X} candidates; exact occurrence identity is required.");
            segment = new(continuation);
        }
    }

    private AliasCellSymbol Own(AliasCellSymbol alias, string path)
    {
        ArgumentNullException.ThrowIfNull(alias);
        return aliases.Contains(alias) ? alias :
            throw new InvalidDataException($"{path} alias cell does not belong to this zone capture.");
    }

    public AliasCellSymbol ResolveAliasCell(PointerRelocation pointer, string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        var entry = Lookup(pointer, fieldPath);
        if (entry.PublicationCell is { } cell) return Own(cell.Symbol, fieldPath);
        return entry.Target is AliasCellReference target ? Own(target.Symbol, fieldPath)
            : throw new InvalidDataException($"{fieldPath} has no captured alias publication identity.");
    }

    public SymbolReference? ResolveAliasCellValue(AliasCellSymbol aliasCell, string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        return writes.GetValueOrDefault(Own(aliasCell, fieldPath))
            .Single(fieldPath, "captured alias-cell value").Target;
    }
}
