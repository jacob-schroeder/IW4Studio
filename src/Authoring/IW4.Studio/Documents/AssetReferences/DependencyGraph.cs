using IW4.Game.Assets;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using Entry = IW4.Studio.Documents.WorkspaceAssetCatalogEntry;

namespace IW4.Studio.Documents.AssetReferences;

public sealed record AssetDependencyRelation(WorkspaceAssetCatalogEntry? Entry, XAssetType AssetType,
    string Name, string FastFile, IReadOnlyList<string> ReferenceFields);

// Both directions of direct workspace references retain field labels.
// Navigation keeps displaced definitions distinct from the winning name.
public sealed class WorkspaceAssetDependencyIndex
{
    private sealed class Vertex(Entry? row, XAssetType type, string name, string file)
    {
        internal readonly Entry? Row = row;
        internal readonly Dictionary<Vertex, HashSet<string>> Uses = [], Users = [];

        internal void Add(Vertex target, string field)
        {
            if (!Uses.TryGetValue(target, out var fields))
            {
                fields = new(StringComparer.Ordinal);
                Uses.Add(target, fields);
                target.Users.Add(this, fields);
            }
            fields.Add(field);
        }

        internal AssetDependencyRelation Describe(HashSet<string> fields) =>
            new(Row, type, name, file, fields.Order(StringComparer.Ordinal).ToArray());
    }

    private readonly Dictionary<Entry, Vertex> exact = [];
    private readonly Dictionary<AssetKey, Vertex> visible = [];
    private readonly IReadOnlyDictionary<long, Entry> active;

    private WorkspaceAssetDependencyIndex(IReadOnlyDictionary<long, Entry> providers) => active = providers;

    public Entry? FindActiveProvider(long providerId) => active.GetValueOrDefault(providerId);
    internal Entry? EffectiveEntry(AssetKey key) => visible.GetValueOrDefault(key)?.Row;

    private static IReadOnlyList<AssetDependencyRelation> Describe(Dictionary<Vertex, HashSet<string>>? edges) =>
        edges?.Select(pair => pair.Key.Describe(pair.Value)).ToArray() ?? [];

    public IReadOnlyList<AssetDependencyRelation> Uses(Entry entry) => Describe(exact.GetValueOrDefault(entry)?.Uses);
    public IReadOnlyList<AssetDependencyRelation> UsedBy(Entry entry) => Describe(exact.GetValueOrDefault(entry)?.Users);
    internal IReadOnlyList<AssetDependencyRelation> UsedBy(AssetKey key) => Describe(visible.GetValueOrDefault(key)?.Users);

    private static bool Owned(Entry row) => row.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition;
    private static bool Local(Entry row) => Owned(row) || row.ProviderZone?.IsTarget == true;

    internal static WorkspaceAssetDependencyIndex Create(IReadOnlyList<Entry> entries,
        LinkAssetPool providers, LinkAssetPool authored, IReadOnlyDictionary<long, Entry> activeProviders,
        IReadOnlyDictionary<long, string> providerFiles, string targetFile, CancellationToken cancellationToken)
    {
        var graph = new WorkspaceAssetDependencyIndex(activeProviders);
        var pending = new List<(Vertex, LinkAssetProvider?, BaseAsset?)>();
        var remaining = new Dictionary<AssetKey, LinkAssetProvider>();
        var edits = authored.Providers.ToHashSet();
        var current = activeProviders.Values.ToHashSet();

        Vertex Hidden(LinkAssetProvider provider) => new(null, provider.SerializedType, provider.OriginalSerializedName, targetFile);
        Vertex FromRow(Entry row)
        {
            string file = Local(row) ? targetFile : row.ResolvedProvider is { } origin
                ? providerFiles.GetValueOrDefault(origin.ProviderId, "Unknown fastfile") : "Not loaded";
            return new(row, row.AssetType, row.OriginalName ?? row.NormalizedName ?? "", file);
        }

        foreach (var provider in providers.Providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!provider.IsReferencePlaceholder) remaining.TryAdd(provider.Key, provider);
        }

        static AssetKey? Key(Entry entry) => entry.NormalizedName is string name
            ? new AssetKey(CanonicalAssetFamily.FromSerializedType(entry.AssetType), name) : null;

        foreach (var group in entries.GroupBy(Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Key is not AssetKey key) continue;
            bool edited = remaining.Remove(key, out var provider) && edits.Contains(provider);
            var main = group.MinBy(entry => edited && Owned(entry) ? 0 : current.Contains(entry) ? 1 :
                Owned(entry) ? 2 : entry.HasDefinition ? 3 : 4)!;
            bool detached = edited && !Local(main);
            var winner = detached ? Hidden(provider!) : FromRow(main);
            graph.visible.Add(key, winner);
            pending.Add((winner, detached || Local(main) ? provider : null, main.Definition));

            // Edges follow the winning name, but navigation must still distinguish displaced definitions.
            var identities = new Dictionary<BaseAsset, Vertex>(ReferenceEqualityComparer.Instance);
            if (!detached && main.Definition is { } loaded) identities.Add(loaded, winner);
            foreach (var row in group)
            {
                var vertex = winner;
                if (row.Definition is { } asset && !identities.TryGetValue(asset, out vertex))
                {
                    vertex = FromRow(row);
                    identities.Add(asset, vertex);
                    pending.Add((vertex, null, asset));
                }
                graph.exact.Add(row, vertex);
            }
        }

        foreach (var (key, provider) in remaining)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var embedded = Hidden(provider);
            graph.visible.Add(key, embedded);
            pending.Add((embedded, provider, null));
        }

        foreach (var (source, provider, definition) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (provider == null && definition == null) continue;
            IEnumerable<(XAssetType, string, string)> links = provider == null
                ? WorkspaceAssetDependencyEnumerator.Enumerate(definition!, cancellationToken)
                : provider.CaptureDependencies(cancellationToken);

            foreach (var (type, wire, field) in links)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), wire);
                if (!graph.visible.TryGetValue(destination, out var target))
                    graph.visible.Add(destination, target = new(null, type, wire, "Not loaded"));
                source.Add(target, field);
            }
        }
        return graph;
    }
}
