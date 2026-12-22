using IW4.Game.Assets;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Runtime.Database;
using static IW4.Studio.Documents.WorkspaceAssetAccess;
using static IW4.Studio.Documents.WorkspaceAssetOrigin;
using static IW4.Studio.Documents.WorkspaceAssetContentSource;

namespace IW4.Studio.Documents;

public enum WorkspaceAssetOrigin
{
    TargetOwnedDefinition, TargetResolvedReference, TargetUnresolvedReference, DependencyOnly, NullRow, OpaqueRow
}

public enum WorkspaceAssetAccess { Editable, ReadOnly, ContentUnavailable }
public enum WorkspaceAssetContentSource { TargetAuthoredBaseline, ResolvedProvider, StructuralOnly, Unavailable }

public readonly record struct WorkspaceDependencyAssetIdentity(Guid DocumentId, long ProviderId);
public sealed record WorkspaceAssetProviderZone(string? LogicalZoneName, bool IsTarget = false);
public sealed record WorkspaceAssetResolvedProvider(long ProviderId, WorkspaceAssetProviderZone Zone);

// One serialized row, including structural rows without an asset name.
public sealed class WorkspaceAssetCatalogEntry
{
    private readonly (FastFileDocument Document, int Index)? binding;

    public TargetZoneRowIdentity? TargetRowIdentity { get; }
    public WorkspaceDependencyAssetIdentity? DependencyIdentity { get; }
    public WorkspaceAssetOrigin Origin { get; }
    public bool IsReferencePlaceholder { get; internal init; }
    public WorkspaceAssetAccess Access { get; }
    public WorkspaceAssetContentSource ContentSource { get; }
    public XAssetType AssetType { get; }
    public string? OriginalName { get; }
    public string? NormalizedName { get; }
    public int? RawHeader { get; }
    public XAssetHeaderKind? HeaderKind { get; }
    public WorkspaceAssetResolvedProvider? ResolvedProvider { get; }
    internal WorkspaceAssetProviderZone? ProviderZone { get; }
    public WorkspaceAssetProviderZone? ResolvedProviderZone => ResolvedProvider?.Zone;
    public string? OverrideSourceFile { get; internal set; }
    public bool IsGeneratedConfigStringBaseline => AssetType == XAssetType.StringTable &&
        (OriginalName ?? NormalizedName)?.Contains("configstrings", StringComparison.OrdinalIgnoreCase) == true;
    public bool HasDefinition => Definition != null;
    internal BaseAsset? Definition { get; }
    internal bool HasTargetProvider => binding.HasValue;
    internal LinkAssetProvider? TargetProvider =>
        binding is { } targetBinding ? targetBinding.Document.TargetProviderAt(targetBinding.Index) : null;

    internal WorkspaceAssetCatalogEntry(TargetZoneRowIdentity? targetRowIdentity, WorkspaceAssetOrigin origin,
        WorkspaceAssetAccess access, WorkspaceAssetContentSource contentSource, XAssetType assetType,
        string? originalName, string? normalizedName, BaseAsset? definition = null, int? rawHeader = null,
        XAssetHeaderKind? headerKind = null, WorkspaceAssetResolvedProvider? resolvedProvider = null,
        WorkspaceAssetProviderZone? providerZone = null, WorkspaceDependencyAssetIdentity? dependencyIdentity = null,
        (FastFileDocument Document, int Index)? targetProvider = null)
    {
        if (targetRowIdentity.HasValue == dependencyIdentity.HasValue)
            throw new ArgumentException("A catalog entry requires exactly one target-row or dependency identity.");

        (TargetRowIdentity, DependencyIdentity, binding) = (targetRowIdentity, dependencyIdentity, targetProvider);
        (Origin, Access, ContentSource, AssetType) = (origin, access, contentSource, assetType);
        (OriginalName, NormalizedName, Definition) = (originalName, normalizedName, definition);
        (RawHeader, HeaderKind) = (rawHeader, headerKind);
        (ResolvedProvider, ProviderZone) = (resolvedProvider, providerZone ?? resolvedProvider?.Zone);
        IsReferencePlaceholder = origin is TargetResolvedReference or TargetUnresolvedReference;
    }

    internal static WorkspaceAssetCatalogEntry Reference(TargetZoneRowIdentity id, XAssetType type,
        string? wire, string? name, BaseAsset? asset, WorkspaceAssetResolvedProvider? provider,
        WorkspaceAssetProviderZone? zone, XAssetListEntrySnapshot? row = null) =>
        new(id, provider is null ? TargetUnresolvedReference : TargetResolvedReference,
            provider is null ? ContentUnavailable : ReadOnly,
            provider is null ? Unavailable : WorkspaceAssetContentSource.ResolvedProvider,
            type, wire, name, provider is null ? null : asset, row?.RawHeader, row?.HeaderKind, provider, zone);
}

public sealed class TargetZoneDocument
{
    private readonly List<WorkspaceAssetCatalogEntry> rows;
    private readonly Dictionary<TargetZoneRowIdentity, WorkspaceAssetCatalogEntry> lookup;

    internal TargetZoneDocument(FastFileWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        (DocumentId, rows) = (workspace.Document.DocumentId, workspace.AssetCatalog.TargetEntries.ToList());
        lookup = rows.ToDictionary(entry => entry.TargetRowIdentity!.Value);
    }

    public Guid DocumentId { get; }
    public IReadOnlyList<WorkspaceAssetCatalogEntry> Rows => rows;
    public bool TryGetRow(TargetZoneRowIdentity identity, out WorkspaceAssetCatalogEntry? row)
        => lookup.TryGetValue(identity, out row);

    public WorkspaceAssetCatalogEntry GetRow(TargetZoneRowIdentity identity) =>
        lookup.GetValueOrDefault(identity) ?? throw new KeyNotFoundException($"Unknown target row {identity.SerializedIndex}.");

    internal void ReplaceRow(TargetZoneRowIdentity identity, WorkspaceAssetCatalogEntry replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (identity.DocumentId != DocumentId || identity != replacement.TargetRowIdentity ||
            identity.SerializedIndex >= rows.Count || !lookup.ContainsKey(identity))
            throw new ArgumentException("The replacement must retain an existing target-row identity.", nameof(replacement));
        rows[identity.SerializedIndex] = lookup[identity] = replacement;
    }

    private TargetZoneRowIdentity Next(int offset = 0) => new(DocumentId, checked(rows.Count + offset));

    internal void AppendPackageRow(WorkspaceAssetCatalogEntry entry)
    {
        var id = Next();
        if (id != entry.TargetRowIdentity)
            throw new InvalidOperationException("The package row is out of order.");
        rows.Add(entry);
        lookup.Add(id, entry);
    }

    internal WorkspaceAssetCatalogEntry AppendReference(WorkspaceAssetCatalogEntry dependency, string serializedName)
    {
        ArgumentNullException.ThrowIfNull(dependency);
        var added = WorkspaceAssetCatalogEntry.Reference(Next(), dependency.AssetType, serializedName,
            dependency.NormalizedName, dependency.Definition, dependency.HasDefinition ? dependency.ResolvedProvider : null,
            dependency.ProviderZone);
        AppendPackageRow(added);
        return added;
    }

    internal WorkspaceAssetCatalogEntry AppendDefinition(BaseAsset definition) => AppendDefinitions([definition])[0];

    internal IReadOnlyList<WorkspaceAssetCatalogEntry> AppendDefinitions(IEnumerable<BaseAsset> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var assets = new List<BaseAsset>();
        foreach (var asset in definitions)
            assets.Add(asset ?? throw new ArgumentException("New asset definitions cannot contain null.", nameof(definitions)));

        var additions = assets.Select((asset, i) =>
        {
            var wire = asset.SerializedAssetName ??
                throw new ArgumentException("A new asset requires a serialized name.", nameof(definitions));
            return new WorkspaceAssetCatalogEntry(Next(i), TargetOwnedDefinition, Editable, TargetAuthoredBaseline,
                asset.SerializedAssetType, wire, AssetKey.FromDefinition(asset).NormalizedName, asset);
        }).ToArray();
        foreach (var added in additions) AppendPackageRow(added);
        return Array.AsReadOnly(additions);
    }
}
