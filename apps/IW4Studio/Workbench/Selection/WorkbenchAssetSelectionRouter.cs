using IW4.Game.Zone;
using IW4.Formats.D3dbsp;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Workbench.Selection;

public sealed record WorkbenchAssetSelectionRoute(
    WorkspaceAssetCatalogEntry? CatalogEntry,
    bool OpensCatalogEditor,
    string? UnavailableReason)
{
    public bool IsResolved => CatalogEntry is not null;
}

/// <summary>
/// Resolves scalar navigator identities into the immutable workspace catalog.
/// Pool selections prefer their exact provider identity and canonicalize
/// serialized aliases only as a deterministic fallback.
/// </summary>
public sealed class WorkbenchAssetSelectionRouter
{
    private readonly WorkspaceAssetCatalog _catalog;
    private readonly TargetZoneDocument? _targetDocument;
    private readonly Lazy<Dictionary<WorkspaceDependencyAssetIdentity, WorkspaceAssetCatalogEntry>> _dependencies;
    private readonly Lazy<PoolSelectionIndex<long>> _entriesByProvider;
    private readonly Lazy<(PoolSelectionIndex<(XAssetType Type, string Name)> Canonical,
        PoolSelectionIndex<string> D3dbsp)> _fallbackIndexes;

    public WorkbenchAssetSelectionRouter(
        WorkspaceAssetCatalog catalog,
        TargetZoneDocument? targetDocument = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        Guid? catalogDocumentId = catalog.TargetEntries
            .Select(entry => entry.TargetRowIdentity?.DocumentId)
            .FirstOrDefault(documentId => documentId is not null);
        if (targetDocument is not null &&
            catalogDocumentId is { } expectedDocumentId &&
            targetDocument.DocumentId != expectedDocumentId)
        {
            throw new ArgumentException(
                "The live target document does not belong to this workspace catalog.",
                nameof(targetDocument));
        }

        _targetDocument = targetDocument;
        _dependencies = new(() => catalog.DependencyEntries.ToDictionary(entry =>
            entry.DependencyIdentity ?? throw new InvalidDataException("Dependency entry has no provider identity.")));
        _entriesByProvider = new(CreateProviderIndex);
        _fallbackIndexes = new(CreateFallbackIndexes);
    }

    public WorkbenchAssetSelectionRoute Resolve(
        WorkbenchAssetSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Identity.TargetRowIdentity is { } targetIdentity)
        {
            var targetEntry = FindTarget(targetIdentity);
            return targetEntry is not null
                ? new WorkbenchAssetSelectionRoute(targetEntry, true, null)
                : Unavailable("This entry is no longer in the open fastfile.");
        }

        if (selection.Identity.DependencyIdentity is { } dependency)
        {
            return _dependencies.Value.TryGetValue(dependency, out var dependencyEntry)
                ? new WorkbenchAssetSelectionRoute(dependencyEntry, true, null)
                : Unavailable("This dependency is unavailable in the current workspace.");
        }

        if (selection.Source == WorkbenchAssetSelectionSource.AssetPool &&
            selection.Access == WorkspaceAssetAccess.Editable)
        {
            var owned = selection.ProviderId is { } id ? _catalog.FindEditablePoolEntry(id) : null;
            if (owned is null || owned.AssetType != selection.AssetType ||
                !string.Equals(owned.NormalizedName, selection.NormalizedName, StringComparison.Ordinal))
                return Unavailable("This asset is no longer editable in the open fastfile.");
            return new WorkbenchAssetSelectionRoute(owned, true, null);
        }

        WorkspaceAssetCatalogEntry? entry = null;
        if (selection.ProviderId is { } providerId && !providerId.IsNone)
            entry = _entriesByProvider.Value.Find(providerId.Value, selection.AssetType);

        if (entry is null)
        {
            var fallback = _fallbackIndexes.Value;
            if (IsD3dbspSelection(selection))
                entry = fallback.D3dbsp.Find(selection.NormalizedName, selection.AssetType);
            entry ??= fallback.Canonical.Find(
                (CanonicalType(selection.AssetType), selection.NormalizedName), selection.AssetType);
        }

        if (entry is null)
        {
            return Unavailable(
                "This asset pool entry has no match in the current workspace.");
        }

        return new WorkbenchAssetSelectionRoute(
            entry,
            OpensCatalogEditor: true,
            UnavailableReason: null);
    }

    private static WorkbenchAssetSelectionRoute Unavailable(string reason) =>
        new(null, OpensCatalogEditor: false, reason);

    private WorkspaceAssetCatalogEntry? FindTarget(TargetZoneRowIdentity identity)
    {
        if (_targetDocument is not null)
            return _targetDocument.TryGetRow(identity, out var row) ? row : null;
        // Frozen catalog rows follow the serialized root order.
        if (identity.SerializedIndex >= _catalog.TargetEntries.Count) return null;
        var entry = _catalog.TargetEntries[identity.SerializedIndex];
        return entry.TargetRowIdentity == identity ? entry : null;
    }

    private PoolSelectionIndex<long> CreateProviderIndex()
    {
        var providers = new PoolSelectionIndex<long>();
        foreach (var entry in _catalog.Entries)
            if (entry.ResolvedProvider is { } provider)
                providers.Add(provider.ProviderId, entry);
        return providers;
    }

    private (PoolSelectionIndex<(XAssetType Type, string Name)> Canonical,
        PoolSelectionIndex<string> D3dbsp) CreateFallbackIndexes()
    {
        var canonical = new PoolSelectionIndex<(XAssetType, string)>();
        var d3dbsp = new PoolSelectionIndex<string>();
        foreach (var candidate in _catalog.Entries)
        {
            if (string.IsNullOrWhiteSpace(candidate.NormalizedName)) continue;
            canonical.Add((CanonicalType(candidate.AssetType), candidate.NormalizedName), candidate);
            if (D3dbspAssetTypeFacts.IsMultiplayerType(candidate.AssetType) &&
                D3dbspAssetTypeFacts.IsD3dbspName(candidate.OriginalName ?? candidate.NormalizedName))
                d3dbsp.Add(candidate.NormalizedName, candidate);
        }
        return (canonical, d3dbsp);
    }

    private static XAssetType CanonicalType(XAssetType type) =>
        XAssetTypeRuntimeMetadataCatalog.TryGet(
            type,
            out XAssetTypeRuntimeMetadata? metadata)
            ? metadata!.CanonicalType
            : type;

    private static bool IsD3dbspSelection(
        WorkbenchAssetSelection selection) =>
        D3dbspAssetTypeFacts.IsMultiplayerType(selection.AssetType) &&
        D3dbspAssetTypeFacts.IsD3dbspName(selection.DisplayName) &&
        !string.IsNullOrWhiteSpace(selection.NormalizedName);
}
