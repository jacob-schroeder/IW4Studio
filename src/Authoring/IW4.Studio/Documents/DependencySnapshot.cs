using IW4.Game.Assets;
using IW4.Linker.Contracts;
using IW4.Studio.Documents.AssetReferences;
using Entry = IW4.Studio.Documents.WorkspaceAssetCatalogEntry;

namespace IW4.Studio.Documents;

public sealed partial class FastFileEditingSession
{
    // Snapshot the applied revision before traversing providers so indexing
    // does not hold the editing lock.
    public WorkspaceAssetDependencyIndex BuildAssetDependencyIndex(CancellationToken cancellationToken)
    {
        var current = new Dictionary<long, Entry>();
        var filenames = new Dictionary<long, string>();
        List<Entry> snapshot;
        LinkAssetPool revision, edits;
        lock (_gate)
        {
            ThrowIfDisposedCore();
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = [.. Document.Rows, .. Workspace.AssetCatalog.DependencyEntries];
            revision = _revision.LinkRequest.Assets;
            edits = _authoredAssets;
            if (!Workspace.IsBlank) IncludePool();
        }

        var file = Workspace.IsBlank ? "New fastfile" : Path.GetFileName(Workspace.SourcePath);
        return WorkspaceAssetDependencyIndex.Create(snapshot, revision, edits, current, filenames, file, cancellationToken);

        void IncludePool()
        {
            var owners = Workspace.LoadedZones.ToDictionary(zone => zone.LoadResult.Context.ZoneOwner);
            var first = new Dictionary<BaseAsset, Entry>(ReferenceEqualityComparer.Instance);
            foreach (var row in snapshot)
                if (row.Definition is { } asset) first.TryAdd(asset, row);

            foreach (var slot in Workspace.LoadedZone.Context.AssetPool.Slots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var provider = slot.ActiveProvider;
                if (provider.IsReferencePlaceholder) continue;
                long id = provider.Id.Value;
                var zone = owners.GetValueOrDefault(provider.Owner);
                filenames[id] = zone == null ? "Unknown fastfile" : Path.GetFileName(zone.PhysicalPath);

                if (!first.TryGetValue(provider.Asset, out var match))
                {
                    var owner = new WorkspaceAssetProviderZone(zone?.LogicalZoneName, zone?.IsTarget == true);
                    var family = CanonicalAssetFamily.FromSerializedType(slot.AssetType);
                    match = new(null, WorkspaceAssetOrigin.DependencyOnly, WorkspaceAssetAccess.ReadOnly,
                        WorkspaceAssetContentSource.ResolvedProvider, slot.AssetType, slot.Name,
                        AssetKey.FromWireName(family, slot.Name).NormalizedName, provider.Asset,
                        resolvedProvider: new(id, owner),
                        dependencyIdentity: new WorkspaceDependencyAssetIdentity(Document.DocumentId, id));
                    snapshot.Add(match);
                }
                current.Add(id, match);
            }
        }
    }
}
