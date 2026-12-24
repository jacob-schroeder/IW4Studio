using IW4.Game.Zone;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Workbench.Selection;

// Most provider and name lookups have one match. Only aliases need additional candidates.
internal sealed class PoolSelectionIndex<TKey> where TKey : notnull
{
    private readonly Dictionary<TKey, WorkspaceAssetCatalogEntry> _first = [];
    private readonly Dictionary<TKey, List<WorkspaceAssetCatalogEntry>> _others = [];

    public void Add(TKey key, WorkspaceAssetCatalogEntry candidate)
    {
        if (_first.TryAdd(key, candidate)) return;
        if (!_others.TryGetValue(key, out var group))
            _others.Add(key, group = []);
        group.Add(candidate);
    }

    public WorkspaceAssetCatalogEntry? Find(TKey key, XAssetType selectedType)
    {
        if (!_first.TryGetValue(key, out var best)) return null;
        if (!_others.TryGetValue(key, out var group)) return best;

        // Equal priorities keep the first entry in catalog order.
        foreach (var candidate in group)
            if (Priority(candidate).CompareTo(Priority(best)) < 0)
                best = candidate;
        return best;

        (bool, bool, bool, int, XAssetType) Priority(WorkspaceAssetCatalogEntry entry) =>
            (entry.AssetType != selectedType, entry.Access != WorkspaceAssetAccess.ReadOnly,
                entry.Origin != WorkspaceAssetOrigin.DependencyOnly,
                entry.TargetRowIdentity?.SerializedIndex ?? int.MaxValue, entry.AssetType);
    }
}
