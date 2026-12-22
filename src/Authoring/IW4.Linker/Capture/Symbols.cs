using System.Buffers.Binary;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Plans;

namespace IW4.Linker;

// Freezing resolves captured addresses to occurrence symbols before they enter
// the immutable object graph.
public sealed partial class ZoneObjectCapture
{
    private Region? Predecessor(Location at, bool strict)
    {
        if (!ranges.TryGetValue((at.Address.BlockType, at.Lifetime), out var group)) return null;
        int left = -1, right = group.Count;
        while (right - left > 1)
        {
            int mid = left + ((right - left) >> 1);
            int pos = group[mid].Offset;
            if (pos > at.Address.Offset || (strict && pos == at.Address.Offset)) right = mid;
            else left = mid;
        }
        return left < 0 ? null : group[left];
    }

    private Region? Inside(Location key)
    {
        var region = Predecessor(key, false);
        return region != null && key.Address.Offset < region.Offset + region.Length ? region : null;
    }

    public int? FindTapeOffset(XBlockAddress cellAddress, long tempEpoch)
    {
        var region = Inside(Locate(cellAddress, tempEpoch));
        return region?.Record.DecodedOffset is int start
            ? checked(start + (cellAddress.Offset - region.Offset)) : null;
    }

    private Region Owner(Location key, string purpose) => Inside(key) ??
        throw new InvalidDataException($"{purpose} {key} has no unique source allocation occurrence.");

    private Region? Live(Read read, XBlockAddress address, int size)
    {
        Region? first = null;
        bool ambiguous = false;
        void Match(Region? hit)
        {
            if (hit == null || first != null) ambiguous = true;
            first = hit;
        }

        long id = address.BlockType == XFileBlockType.TEMP ? read.Epoch : RootEpoch;
        if (id < 1 || id > epochs.Count)
            throw new InvalidDataException($"TEMP lifetime {id} was not recorded.");
        for (Epoch? lifetime = epochs[(int)(id - 1)]; lifetime != null; lifetime = lifetime.Parent)
        {
            long sequenceId = read.Id.Value;
            if (sequenceId < lifetime.Start || sequenceId >= lifetime.End)
                throw new InvalidDataException($"Pointer event {sequenceId} lies outside TEMP lifetime {lifetime.Id}.");
            var at = Locate(address, lifetime.Id);
            // Empty views may match a new allocation and the one-past end of its predecessor.
            if (size == 0 && starts.TryGetValue(at, out var exact)) Match(exact);
            if (Predecessor(at, size == 0) is Region region)
            {
                int end = checked(region.Offset + region.Length);
                if (checked(address.Offset + size) <= end) Match(region);
            }
        }
        return ambiguous ? null : first;
    }

    private List<BoundarySymbol> PrepareRegions()
    {
        var edges = new List<BoundarySymbol>();
        foreach (var read in reads.Values)
        {
            if (read.Checked is not { Size: 0 } view) continue;
            view.Owner = Live(read, view.Address, 0);
            if (view.Owner != null) continue;
            var id = view.Reserved ?? throw new InvalidDataException("Zero-byte target validation has no reserved boundary identity.");
            var edge = new BoundarySymbol(new BoundaryEvent(id, view.Address.BlockType, view.Address.Offset, view.Epoch));
            view.Boundary = edge;
            edges.Add(edge);
        }

        bool Fits(XFileBlockType block, int pos, int size) => pos >= 0 && (uint)block < layout.BlockSizes.Count &&
            (long)pos + size <= layout.BlockSizes[(int)block];

        if (layout.BlockSizes.Count != XFile.BlockCount)
            throw new InvalidDataException("XFile does not declare the seven PS3 block extents.");
        foreach (var region in regions.Values)
        {
            var allocation = region.Record;
            if (!Fits(allocation.DestinationBlock, allocation.DestinationOffset, allocation.Length))
                throw new InvalidDataException($"Allocation occurrence {allocation.Occurrence.Value} lies outside its declared XFile block extent.");
        }
        foreach (var edge in edges)
        {
            var boundary = edge.Boundary;
            if (boundary.TempEpoch < 1 || !Fits(boundary.DestinationBlock, boundary.DestinationOffset, 0))
                throw new InvalidDataException($"Boundary occurrence {boundary.Occurrence.Value} lies outside its declared XFile block extent.");
        }
        foreach (var region in regions.Values) region.Symbol = new(region.Record);
        foreach (var (id, region) in texts)
        {
            if (region.Text is not null)
                throw new InvalidDataException("One materialization occurrence was marked as more than one XString.");
            region.Text = new(id, region.Symbol);
        }
        return edges;
    }

    private AllocationReference Direct(Location at, string role)
    {
        var owner = Owner(at, role);
        return new(owner.Symbol, checked(at.Address.Offset - owner.Offset), false);
    }

    private static SymbolReference Storage(Region region, int offset, bool end)
    {
        int delta = checked(offset - region.Offset);
        return delta == 0 && region.Text is { } text
            ? new XStringReference(text) : new AllocationReference(region.Symbol, delta, end);
    }

    private readonly Dictionary<Location, LocalAssetProviderSymbol> cells = [];
    private readonly Dictionary<(Region, int), AliasCellSymbol> aliases = [];

    private AliasCellReference Alias(Region region, int offset)
    {
        if (!aliases.TryGetValue((region, offset), out var symbol))
        {
            symbol = new(Issue(), region.Symbol, checked(offset - region.Offset));
            aliases.Add((region, offset), symbol);
        }
        return new(symbol);
    }

    private void ResolveProviders(List<ImportedAssetProviderSymbol> imports, List<AssetProviderSelectionEvent> selections)
    {
        var known = new Dictionary<long, AssetProviderSymbol>();
        foreach (var provider in providers)
        {
            var reg = provider.Provider!;
            provider.Local = new(reg.Id, Direct(reg.Cell, "provider cell"), provider.Body!.Symbol);
            if (!known.TryAdd(reg.Incoming, provider.Local))
                throw new InvalidDataException("A provider correlation identity was registered more than once in one zone object.");
        }
        foreach (var provider in providers)
        {
            var reg = provider.Provider!;
            var selectionId = Issue();
            if (!known.TryGetValue(reg.Active, out var active))
            {
                var external = new ImportedAssetProviderSymbol(Issue());
                imports.Add(external);
                known.Add(reg.Active, active = external);
            }
            selections.Add(new(selectionId, provider.Local!, active));
            if (!cells.TryAdd(reg.Cell, provider.Local!))
                throw new InvalidDataException("More than one local provider claims the same durable provider cell.");
        }
    }

    private SymbolReference? Destination(Read read, SerializedPointerForm form)
    {
        if (form == SerializedPointerForm.Null) return null;
        if (read.Local != null) return new AssetProviderReference(read.Local);
        if (form is SerializedPointerForm.Insert or SerializedPointerForm.Inline)
        {
            if (read.Body == null)
                throw new InvalidDataException($"Inline pointer occurrence {read.Id.Value} has no materialization occurrence.");
            return Storage(read.Body, read.Body.Offset, false);
        }

        var addr = XPointerCodec.Decode(read.Raw);
        if (read.Checked is View view && view.Address != addr)
            throw new InvalidDataException("Validated target address differs from the encoded pointer target.");
        bool indirect = form == SerializedPointerForm.PackedAlias;
        if (!indirect && read.Checked is { Size: 0 } empty)
        {
            if (empty.Owner != null) return Storage(empty.Owner, addr.Offset, true);
            return new BoundaryReference(empty.Boundary ??
                throw new InvalidDataException("Zero-byte target has no bound occurrence identity."));
        }
        var region = Live(read, addr, indirect ? 4 : 1) ??
            throw new InvalidDataException($"Packed target {addr} has no unique live allocation occurrence at pointer event {read.Id.Value}.");
        if (!indirect) return Storage(region, addr.Offset, false);
        return cells.TryGetValue(Locate(addr, region.Record.TempEpoch), out var local)
            ? new AssetProviderReference(local) : Alias(region, addr.Offset);
    }

    private static long? Lifetime(SymbolReference? value) => value switch
    {
        AllocationReference allocation => allocation.Symbol.Allocation.TempEpoch,
        XStringReference text => text.Symbol.Allocation.Allocation.TempEpoch,
        BoundaryReference boundary => boundary.Symbol.Boundary.TempEpoch,
        AliasCellReference cell => cell.Symbol.Allocation.Allocation.TempEpoch,
        AssetProviderReference provider => provider.Symbol is LocalAssetProviderSymbol local
            ? local.ProviderCell.Symbol.Allocation.TempEpoch : 1,
        null => null,
        _ => throw new InvalidDataException("Unknown symbolic pointer target.")
    };

    private PointerRelocation Relocate(Read read, HashSet<int> used)
    {
        long number = read.Id.Value;
        int? at = read.Offset;
        if (read.Cell is Location cell) at ??= FindTapeOffset(cell.Address, cell.Lifetime);
        if (at is not int pos)
            throw new InvalidDataException($"Pointer occurrence {number} has no unique decoded-tape coordinate.");
        if (pos < 0 || pos > tape.Length - 4 || !used.Add(pos))
            throw new InvalidDataException($"Pointer occurrence {number} has a duplicate or invalid relocation tape cell.");
        if (read.Raw != BinaryPrimitives.ReadInt32BigEndian(tape.Span[pos..]))
            throw new InvalidDataException($"Pointer occurrence {number} is not idempotent with its decoded tape word.");
        AllocationReference? source = read.Cell is Location location ? Direct(location, "pointer source") : null;
        bool aliasMode = read.Mode == XPointerResolutionMode.AliasCell;
        var form = read.Kind switch
        {
            PointerType.Inline => SerializedPointerForm.Inline,
            PointerType.Insert => SerializedPointerForm.Insert,
            PointerType.Null => SerializedPointerForm.Null,
            PointerType.Offset => aliasMode ? SerializedPointerForm.PackedAlias : SerializedPointerForm.PackedDirect,
            _ => throw new InvalidDataException("Unknown serialized pointer form.")
        };
        var target = Destination(read, form);
        AliasCellReference? publication = null;
        if (aliasMode && read.Local == null && read.Kind is PointerType.Insert or PointerType.Inline)
        {
            var publish = read.Kind == PointerType.Insert ? read.Insert : read.Cell;
            if (publish is Location key) publication = Alias(Owner(key, "alias publication cell"), key.Address.Offset);
        }
        return new(read.Id, pos, 4, SerializedByteOrder.BigEndian, read.Raw, form, read.Mode, source,
            read.Epoch, source?.Symbol.Allocation.TempEpoch, Lifetime(target), target, publication);
    }

    public ZoneObjectFile Freeze()
    {
        Writable();
        finished = true;
        if (current.Id != RootEpoch)
            throw new InvalidDataException("TEMP lifetime stack was not balanced before freezing the zone object.");
        if (pending.Count > 0)
            throw new InvalidDataException("An inline pointer has no subsequent materialization occurrence.");
        if (reads.Values.Any(read => read.Kind == PointerType.Insert && read.Pending is { Staged: null }))
            throw new InvalidDataException("An insert pointer was not associated with its durable LARGE cell.");
        if (inserts.Count > 0)
            throw new InvalidDataException("A durable insert pointer cell was never associated with a -2 source pointer.");

        var boundaries = PrepareRegions();
        var imports = new List<ImportedAssetProviderSymbol>();
        var selected = new List<AssetProviderSelectionEvent>(providers.Count);
        ResolveProviders(imports, selected);
        var used = new HashSet<int>();
        var pointers = reads.Values.Select(read => Relocate(read, used)).ToList();
        return new ZoneObjectFile(tape, layout, regions.Values.Select(region => region.Record),
            epochs.Select(epoch => new TempLifetime(epoch.Id, epoch.Start, epoch.End)),
            regions.Values.Select(region => region.Symbol).ToArray(), providers.Select(provider => provider.Local!).ToList(),
            imports, selected, texts.Select(text => text.Region.Text!).ToList(),
            aliases.Values.ToList(), boundaries.ToArray(), pointers);
    }
}
