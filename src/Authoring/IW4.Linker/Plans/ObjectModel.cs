using System.Collections.ObjectModel;
using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Linker.Plans;

// A TEMP address can be reused. Identify each allocation by its capture event.
public readonly record struct CaptureOccurrence(long Value)
{
    internal static CaptureOccurrence Create(long value)
    {
        if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
        return new(value);
    }
}

public enum MaterializationKind { StreamCopy, RuntimeZeroFill, VirtualReservation, InsertCell, CString }

public sealed record TempLifetime(long Epoch, long BeginSequence, long EndSequence);

public sealed record AllocationEvent(CaptureOccurrence Occurrence, int? DecodedOffset, int Length,
    XFileBlockType DestinationBlock, int DestinationOffset, int Alignment, MaterializationKind Kind, long TempEpoch);

public sealed record BoundaryEvent(CaptureOccurrence Occurrence, XFileBlockType DestinationBlock,
    int DestinationOffset, long TempEpoch);

public abstract class ZoneSymbol
{
    public CaptureOccurrence Occurrence { get; }
    internal ZoneSymbol(CaptureOccurrence occurrence) { Occurrence = occurrence; }
}

public sealed class BoundarySymbol : ZoneSymbol
{
    public BoundaryEvent Boundary { get; }
    internal BoundarySymbol(BoundaryEvent boundary) : base(boundary.Occurrence) { Boundary = boundary; }
}

public sealed class AllocationSymbol : ZoneSymbol
{
    public AllocationEvent Allocation { get; }
    internal AllocationSymbol(AllocationEvent allocation) : base(allocation.Occurrence) { Allocation = allocation; }
}

public sealed class XStringSymbol : ZoneSymbol
{
    public AllocationSymbol Allocation { get; }
    internal XStringSymbol(CaptureOccurrence occurrence, AllocationSymbol allocation) : base(occurrence)
        => Allocation = allocation;
}

public sealed class AliasCellSymbol : ZoneSymbol
{
    public AllocationSymbol Allocation { get; }
    public int Addend { get; }
    internal AliasCellSymbol(CaptureOccurrence occurrence, AllocationSymbol allocation, int addend)
        : base(occurrence) => (Allocation, Addend) = (allocation, addend);
}

public abstract class AssetProviderSymbol : ZoneSymbol
{
    internal AssetProviderSymbol(CaptureOccurrence occurrence) : base(occurrence) { }
}

public sealed class ImportedAssetProviderSymbol : AssetProviderSymbol
{
    internal ImportedAssetProviderSymbol(CaptureOccurrence occurrence) : base(occurrence) { }
}

public sealed class LocalAssetProviderSymbol : AssetProviderSymbol
{
    public AllocationReference ProviderCell { get; }
    public AllocationSymbol Materialization { get; }
    internal LocalAssetProviderSymbol(CaptureOccurrence occurrence, AllocationReference providerCell,
        AllocationSymbol materialization) : base(occurrence)
        => (ProviderCell, Materialization) = (providerCell, materialization);
}

public sealed record AssetProviderSelectionEvent(CaptureOccurrence Occurrence,
    LocalAssetProviderSymbol Incoming, AssetProviderSymbol ActiveProvider);

public abstract record SymbolReference(int Addend, bool AllowsEndAddress = false);
public sealed record BoundaryReference(BoundarySymbol Symbol) : SymbolReference(0);
public sealed record AllocationReference(AllocationSymbol Symbol, int Addend = 0,
    bool AllowsEndAddress = false) : SymbolReference(Addend, AllowsEndAddress);
public sealed record AliasCellReference(AliasCellSymbol Symbol, int Addend = 0) : SymbolReference(Addend);
public sealed record XStringReference(XStringSymbol Symbol, int Addend = 0) : SymbolReference(Addend);
public sealed record AssetProviderReference(AssetProviderSymbol Symbol, int Addend = 0) : SymbolReference(Addend);

public enum SerializedByteOrder { BigEndian }
public enum SerializedPointerForm { Null, Inline, Insert, PackedDirect, PackedAlias }

// The source allocation lifetime may differ from the ambient TEMP lifetime
// when a parent pointer is patched while a nested TEMP body is active.
public sealed record PointerRelocation(CaptureOccurrence Occurrence, int TapeOffset, int Width,
    SerializedByteOrder ByteOrder, int CapturedRaw, SerializedPointerForm Form,
    XPointerResolutionMode ResolutionMode, AllocationReference? Source, long AmbientTempEpoch,
    long? SourceAllocationTempEpoch, long? TargetTempEpoch, SymbolReference? Target,
    AliasCellReference? PublicationCell);

// Frozen object graph with symbolic allocation and provider identities.
public sealed class ZoneObjectFile
{
    public ReadOnlyMemory<byte> DecodedTape { get; }
    public XFile DeclaredLayout { get; }
    public ReadOnlyCollection<AllocationEvent> AllocationLedger { get; }
    public ReadOnlyCollection<TempLifetime> TempLifetimes { get; }
    public ReadOnlyCollection<AllocationSymbol> Allocations { get; }
    public ReadOnlyCollection<LocalAssetProviderSymbol> LocalAssetProviders { get; }
    public ReadOnlyCollection<ImportedAssetProviderSymbol> ImportedAssetProviders { get; }
    public ReadOnlyCollection<AssetProviderSelectionEvent> ProviderSelections { get; }
    public ReadOnlyCollection<XStringSymbol> XStrings { get; }
    public ReadOnlyCollection<AliasCellSymbol> AliasCells { get; }
    public ReadOnlyCollection<BoundarySymbol> Boundaries { get; }
    public ReadOnlyCollection<PointerRelocation> Relocations { get; }

    internal ZoneObjectFile(ReadOnlyMemory<byte> decodedTape, XFile declaredLayout,
        IEnumerable<AllocationEvent> allocationLedger, IEnumerable<TempLifetime> tempLifetimes,
        IEnumerable<AllocationSymbol> allocations, IEnumerable<LocalAssetProviderSymbol> localProviders,
        IEnumerable<ImportedAssetProviderSymbol> importedProviders,
        IEnumerable<AssetProviderSelectionEvent> providerSelections, IEnumerable<XStringSymbol> strings,
        IEnumerable<AliasCellSymbol> aliases, IEnumerable<BoundarySymbol> boundaries,
        IEnumerable<PointerRelocation> relocations)
    {
        static ReadOnlyCollection<T> Copy<T>(IEnumerable<T> items) => Array.AsReadOnly(items.ToArray());

        (DecodedTape, DeclaredLayout) = (decodedTape,
            new XFile(declaredLayout.Size, declaredLayout.ExternalSize, declaredLayout.BlockSizes));
        AllocationLedger = Copy(allocationLedger);
        TempLifetimes = Copy(tempLifetimes);
        Allocations = Copy(allocations);
        LocalAssetProviders = Copy(localProviders);
        ImportedAssetProviders = Copy(importedProviders);
        ProviderSelections = Copy(providerSelections);
        XStrings = Copy(strings);
        AliasCells = Copy(aliases);
        Boundaries = Copy(boundaries);
        Relocations = Copy(relocations);

        var ids = new HashSet<long>();
        IEnumerable<ZoneSymbol>[] groups = [Allocations, LocalAssetProviders, ImportedAssetProviders,
            XStrings, AliasCells, Boundaries];
        foreach (var group in groups)
            foreach (var item in group)
                if (item.Occurrence.Value < 1 || !ids.Add(item.Occurrence.Value))
                    throw new InvalidDataException("Zone object contains duplicate or invalid symbol occurrence identities.");
    }
}
