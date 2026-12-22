using System.Buffers.Binary;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Plans;

namespace IW4.Linker;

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
        var r = Predecessor(key, false);
        return r != null && key.Address.Offset < r.Offset + r.Length ? r : null;
    }

    public int? FindTapeOffset(XBlockAddress cellAddress, long tempEpoch)
    {
        var r = Inside(Locate(cellAddress, tempEpoch));
        return r?.Record.DecodedOffset is int start
            ? checked(start + (cellAddress.Offset - r.Offset)) : null;
    }

    private Region Owner(Location key, string purpose) => Inside(key) ??
        throw new InvalidDataException($"{purpose} {key} has no unique source allocation occurrence.");

    private Region? Live(Read p, XBlockAddress address, int size)
    {
        Region? first = null;
        bool ambiguous = false;
        void Match(Region? hit)
        {
            if (hit == null || first != null) ambiguous = true;
            first = hit;
        }

        long id = address.BlockType == XFileBlockType.TEMP ? p.Epoch : RootEpoch;
        if (id < 1 || id > epochs.Count)
            throw new InvalidDataException($"TEMP lifetime {id} was not recorded.");
        for (Epoch? lifetime = epochs[(int)(id - 1)]; lifetime != null; lifetime = lifetime.Parent)
        {
            long sequenceId = p.Id.Value;
            if (sequenceId < lifetime.Start || sequenceId >= lifetime.End)
                throw new InvalidDataException($"Pointer event {sequenceId} lies outside TEMP lifetime {lifetime.Id}.");
            var at = Locate(address, lifetime.Id);
            // Empty views may match a new allocation and the one-past end of its predecessor.
            if (size == 0 && starts.TryGetValue(at, out var exact)) Match(exact);
            if (Predecessor(at, size == 0) is Region r)
            {
                int end = checked(r.Offset + r.Length);
                if (checked(address.Offset + size) <= end) Match(r);
            }
        }
        return ambiguous ? null : first;
    }

    private List<BoundarySymbol> PrepareRegions()
    {
        var edges = new List<BoundarySymbol>();
        foreach (var p in reads.Values)
        {
            if (p.Checked is not { Size: 0 } v) continue;
            v.Owner = Live(p, v.Address, 0);
            if (v.Owner != null) continue;
            var id = v.Reserved ?? throw new InvalidDataException("Zero-byte target validation has no reserved boundary identity.");
            var edge = new BoundarySymbol(new BoundaryEvent(id, v.Address.BlockType, v.Address.Offset, v.Epoch));
            v.Boundary = edge;
            edges.Add(edge);
        }

        bool Fits(XFileBlockType block, int pos, int size) => pos >= 0 && (uint)block < layout.BlockSizes.Count &&
            (long)pos + size <= layout.BlockSizes[(int)block];

        if (layout.BlockSizes.Count != XFile.BlockCount)
            throw new InvalidDataException("XFile does not declare the seven PS3 block extents.");
        foreach (var region in regions.Values)
        {
            var e = region.Record;
            if (!Fits(e.DestinationBlock, e.DestinationOffset, e.Length))
                throw new InvalidDataException($"Allocation occurrence {e.Occurrence.Value} lies outside its declared XFile block extent.");
        }
        foreach (var edge in edges)
        {
            var b = edge.Boundary;
            if (b.TempEpoch < 1 || !Fits(b.DestinationBlock, b.DestinationOffset, 0))
                throw new InvalidDataException($"Boundary occurrence {b.Occurrence.Value} lies outside its declared XFile block extent.");
        }
        foreach (var r in regions.Values) r.Symbol = new(r.Record);
        foreach (var (id, r) in texts)
        {
            if (r.Text is not null)
                throw new InvalidDataException("One materialization occurrence was marked as more than one XString.");
            r.Text = new(id, r.Symbol);
        }
        return edges;
    }

    private AllocationReference Direct(Location at, string role)
    {
        var owner = Owner(at, role);
        return new(owner.Symbol, checked(at.Address.Offset - owner.Offset), false);
    }

    private static SymbolReference Storage(Region r, int offset, bool end)
    {
        int delta = checked(offset - r.Offset);
        return delta == 0 && r.Text is { } text
            ? new XStringReference(text) : new AllocationReference(r.Symbol, delta, end);
    }

    private readonly Dictionary<Location, LocalAssetProviderSymbol> cells = [];
    private readonly Dictionary<(Region, int), AliasCellSymbol> aliases = [];

    private AliasCellReference Alias(Region r, int offset)
    {
        if (!aliases.TryGetValue((r, offset), out var symbol))
        {
            symbol = new(Issue(), r.Symbol, checked(offset - r.Offset));
            aliases.Add((r, offset), symbol);
        }
        return new(symbol);
    }

    private void ResolveProviders(List<ImportedAssetProviderSymbol> imports, List<AssetProviderSelectionEvent> selections)
    {
        var known = new Dictionary<long, AssetProviderSymbol>();
        foreach (var p in providers)
        {
            var reg = p.Provider!;
            p.Local = new(reg.Id, Direct(reg.Cell, "provider cell"), p.Body!.Symbol);
            if (!known.TryAdd(reg.Incoming, p.Local))
                throw new InvalidDataException("A provider correlation identity was registered more than once in one zone object.");
        }
        foreach (var p in providers)
        {
            var reg = p.Provider!;
            var selectionId = Issue();
            if (!known.TryGetValue(reg.Active, out var active))
            {
                var external = new ImportedAssetProviderSymbol(Issue());
                imports.Add(external);
                known.Add(reg.Active, active = external);
            }
            selections.Add(new(selectionId, p.Local!, active));
            if (!cells.TryAdd(reg.Cell, p.Local!))
                throw new InvalidDataException("More than one local provider claims the same durable provider cell.");
        }
    }

    private SymbolReference? Destination(Read p, SerializedPointerForm form)
    {
        if (form == SerializedPointerForm.Null) return null;
        if (p.Local != null) return new AssetProviderReference(p.Local);
        if (form is SerializedPointerForm.Insert or SerializedPointerForm.Inline)
        {
            if (p.Body == null)
                throw new InvalidDataException($"Inline pointer occurrence {p.Id.Value} has no materialization occurrence.");
            return Storage(p.Body, p.Body.Offset, false);
        }

        var addr = XPointerCodec.Decode(p.Raw);
        if (p.Checked is View v && v.Address != addr)
            throw new InvalidDataException("Validated target address differs from the encoded pointer target.");
        bool indirect = form == SerializedPointerForm.PackedAlias;
        if (!indirect && p.Checked is { Size: 0 } empty)
        {
            if (empty.Owner != null) return Storage(empty.Owner, addr.Offset, true);
            return new BoundaryReference(empty.Boundary ??
                throw new InvalidDataException("Zero-byte target has no bound occurrence identity."));
        }
        var r = Live(p, addr, indirect ? 4 : 1) ??
            throw new InvalidDataException($"Packed target {addr} has no unique live allocation occurrence at pointer event {p.Id.Value}.");
        if (!indirect) return Storage(r, addr.Offset, false);
        return cells.TryGetValue(Locate(addr, r.Record.TempEpoch), out var local)
            ? new AssetProviderReference(local) : Alias(r, addr.Offset);
    }

    private static long? Lifetime(SymbolReference? value) => value switch
    {
        AllocationReference a => a.Symbol.Allocation.TempEpoch,
        XStringReference t => t.Symbol.Allocation.Allocation.TempEpoch,
        BoundaryReference b => b.Symbol.Boundary.TempEpoch,
        AliasCellReference c => c.Symbol.Allocation.Allocation.TempEpoch,
        AssetProviderReference provider => provider.Symbol is LocalAssetProviderSymbol local
            ? local.ProviderCell.Symbol.Allocation.TempEpoch : 1,
        null => null,
        _ => throw new InvalidDataException("Unknown symbolic pointer target.")
    };

    private PointerRelocation Relocate(Read p, HashSet<int> used)
    {
        long number = p.Id.Value;
        int? at = p.Offset;
        if (p.Cell is Location cell) at ??= FindTapeOffset(cell.Address, cell.Lifetime);
        if (at is not int pos)
            throw new InvalidDataException($"Pointer occurrence {number} has no unique decoded-tape coordinate.");
        if (pos < 0 || pos > tape.Length - 4 || !used.Add(pos))
            throw new InvalidDataException($"Pointer occurrence {number} has a duplicate or invalid relocation tape cell.");
        if (p.Raw != BinaryPrimitives.ReadInt32BigEndian(tape.Span[pos..]))
            throw new InvalidDataException($"Pointer occurrence {number} is not idempotent with its decoded tape word.");
        AllocationReference? source = p.Cell is Location location ? Direct(location, "pointer source") : null;
        bool aliasMode = p.Mode == XPointerResolutionMode.AliasCell;
        var form = p.Kind switch
        {
            PointerType.Inline => SerializedPointerForm.Inline,
            PointerType.Insert => SerializedPointerForm.Insert,
            PointerType.Null => SerializedPointerForm.Null,
            PointerType.Offset => aliasMode ? SerializedPointerForm.PackedAlias : SerializedPointerForm.PackedDirect,
            _ => throw new InvalidDataException("Unknown serialized pointer form.")
        };
        var target = Destination(p, form);
        AliasCellReference? publication = null;
        if (aliasMode && p.Local == null && p.Kind is PointerType.Insert or PointerType.Inline)
        {
            var publish = p.Kind == PointerType.Insert ? p.Insert : p.Cell;
            if (publish is Location key) publication = Alias(Owner(key, "alias publication cell"), key.Address.Offset);
        }
        return new(p.Id, pos, 4, SerializedByteOrder.BigEndian, p.Raw, form, p.Mode, source,
            p.Epoch, source?.Symbol.Allocation.TempEpoch, Lifetime(target), target, publication);
    }

    public ZoneObjectFile Freeze()
    {
        Writable();
        finished = true;
        if (current.Id != RootEpoch)
            throw new InvalidDataException("TEMP lifetime stack was not balanced before freezing the zone object.");
        if (pending.Count > 0)
            throw new InvalidDataException("An inline pointer has no subsequent materialization occurrence.");
        if (reads.Values.Any(p => p.Kind == PointerType.Insert && p.Pending is { Staged: null }))
            throw new InvalidDataException("An insert pointer was not associated with its durable LARGE cell.");
        if (inserts.Count > 0)
            throw new InvalidDataException("A durable insert pointer cell was never associated with a -2 source pointer.");

        var boundaries = PrepareRegions();
        var imports = new List<ImportedAssetProviderSymbol>();
        var selected = new List<AssetProviderSelectionEvent>(providers.Count);
        ResolveProviders(imports, selected);
        var used = new HashSet<int>();
        var pointers = reads.Values.Select(p => Relocate(p, used)).ToList();
        return new ZoneObjectFile(tape, layout, regions.Values.Select(r => r.Record),
            epochs.Select(e => new TempLifetime(e.Id, e.Start, e.End)),
            regions.Values.Select(r => r.Symbol).ToArray(), providers.Select(p => p.Local!).ToList(),
            imports, selected, texts.Select(t => t.Region.Text!).ToList(),
            aliases.Values.ToList(), boundaries.ToArray(), pointers);
    }
}
