using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Plans;

namespace IW4.Linker.Linking;

public sealed record ZoneScriptStringRow(int Index, string? Text, int AssetUseCount);

// Linking returns a complete decoded zone or errors without a partial result.
public sealed class ZoneLinkResult
{
    private readonly Lazy<ReadOnlyMemory<byte>>? decoded;
    internal IReadOnlyList<ReadOnlyMemory<byte>> Segments { get; private set; }
    public bool Succeeded => decoded is not null;
    public ReadOnlyMemory<byte>? DecodedBytes => decoded?.Value;
    public int DecodedLength => Segments.Sum(segment => segment.Length);

    // Only consumers that request a contiguous decoded zone pay for one.
    private ReadOnlyMemory<byte> Flatten()
    {
        var segments = Segments;
        if (segments.Count == 1) return segments[0];
        var result = new byte[segments.Sum(segment => segment.Length)];
        int offset = 0;
        foreach (var segment in segments)
        {
            segment.Span.CopyTo(result.AsSpan(offset));
            offset += segment.Length;
        }
        Segments = [result];
        return result;
    }

    public XFile? XFile { get; }
    public uint LanguageMask { get; }
    public uint SelectedLanguageMask { get; }
    public IReadOnlyList<DbHeaderImageStreamLanguageTable> ImageStreamLanguageTables { get; }
    public IReadOnlyList<string> Errors { get; }

    private ZoneLinkResult(IReadOnlyList<ReadOnlyMemory<byte>>? segments, XFile? file, uint languages, uint selected,
        IEnumerable<DbHeaderImageStreamLanguageTable> imageStreamLanguageTables, string[] messages)
    {
        Segments = segments ?? [];
        if (segments is not null) decoded = new(Flatten);
        (XFile, LanguageMask, SelectedLanguageMask) = (file, languages, selected);
        ImageStreamLanguageTables = Array.AsReadOnly(imageStreamLanguageTables.Select(table => table == null
            ? throw new ArgumentException("Image-stream language tables cannot contain null.", nameof(imageStreamLanguageTables))
            : new DbHeaderImageStreamLanguageTable(table.SerializedIndex, table.LanguageMask, table.ImageStreamEntries)).ToArray());
        Errors = Array.AsReadOnly(messages);
    }

    internal static ZoneLinkResult Failure(string message) => new(null, null, 0, 0, [], [message]);
    internal static ZoneLinkResult Success(IReadOnlyList<ReadOnlyMemory<byte>> decodedBytes, XFile xfile, uint languageMask,
        uint selectedLanguageMask, IEnumerable<DbHeaderImageStreamLanguageTable> imageStreamLanguageTables)
        => new(decodedBytes, xfile, languageMask, selectedLanguageMask, imageStreamLanguageTables, []);
}

// Selects providers by logical identity and emits each frozen plan once.
public sealed class ZoneLinker
{
    public static bool SupportsExternalReference(XAssetType serializedType)
        => ExternalAssetLinkPlan.Supports(serializedType);

    private sealed class Node(AssetKey key, XAssetType type, AssetLinkPlan plan)
    {
        internal readonly AssetKey Key = key;
        internal readonly XAssetType Type = type;
        internal readonly AssetLinkPlan Plan = plan;

        internal bool Matches(XAssetType wireType, string name)
            => Type == wireType && Plan.OriginalSerializedName == name;
    }

    private sealed class Resolver
    {
        private readonly Dictionary<AssetKey, Node> owned = [], references = [], synthetic = [], authority = [];

        internal Resolver(ZoneLinkRequest input)
        {
            foreach (var asset in input.Assets.Providers)
            {
                var pool = asset.IsReferencePlaceholder ? references : owned;
                pool.TryAdd(asset.Key, new(asset.Key, asset.SerializedType, asset.Plan));
            }
        }

        private Node External(AssetKey key, XAssetType type, string name, string claim)
        {
            if (!synthetic.TryGetValue(key, out var node))
            {
                node = new(key, type, ExternalAssetLinkPlan.CreateSynthetic(key, type, name));
                synthetic.Add(key, node);
            }
            else if (!node.Matches(type, name))
                throw new InvalidDataException($"External {claim} for {key} make conflicting serialized claims.");
            return node;
        }

        internal Node? Root(LinkRoot root)
        {
            if (root.Intent is LinkRootIntent.Null or LinkRootIntent.OpaqueNative) return null;
            if (root.Intent is not (LinkRootIntent.External or LinkRootIntent.Owned))
                throw new InvalidDataException($"Unsupported root intent '{root.Intent}'.");
            var label = $"{root.Intent} root '{root.EntryId}'";
            var key = root.Asset ?? throw new InvalidDataException($"{label} has no logical asset key.");
            var name = root.OriginalSerializedName;
            var type = root.SerializedType;
            if (root.Intent == LinkRootIntent.External)
            {
                if (name == null) throw new InvalidDataException($"{label} has no serialized name.");
                if (!references.TryGetValue(key, out var stub)) return External(key, type, name, "roots");
                if (!stub.Matches(type, name))
                    throw new InvalidDataException($"{label} does not match its selected reference provider for {key}.");
                return stub;
            }

            if (!owned.TryGetValue(key, out var full))
                throw new InvalidDataException($"{label} has no full provider for {key}.");
            if (full.Type != type)
                throw new InvalidDataException($"{label} uses serialized type {type}, but its selected provider uses {full.Type}.");
            if (full.Plan.OriginalSerializedName != name)
                throw new InvalidDataException($"{label} does not match the exact serialized name of its selected provider for {key}.");
            return full;
        }

        internal void Claim(Node node)
        {
            if (!authority.TryAdd(node.Key, node) && authority[node.Key] != node)
                throw new InvalidDataException($"Roots select more than one authoritative provider for {node.Key}.");
        }

        internal Node? Find(Node owner, AssetDependency dependency, bool required)
        {
            var key = dependency.Key;
            var result = authority.GetValueOrDefault(key) ?? owned.GetValueOrDefault(key)
                ?? references.GetValueOrDefault(key);
            if (result == null && dependency.ExternalSerializedName is string wire)
                result = External(key, dependency.SerializedType, wire, "dependencies");
            if (result == null && required)
                throw new InvalidDataException($"{dependency.FieldPath} on provider {owner.Key} depends on {key}, but the pool contains no provider.");
            if (result != null && result.Type != dependency.SerializedType)
                throw new InvalidDataException($"{dependency.FieldPath} on provider {owner.Key} expects dependency {key} as {dependency.SerializedType}, but its selected provider uses {result.Type}.");
            return result;
        }
    }

    private static void CheckIntents(IReadOnlyList<LinkRoot> roots)
    {
        Dictionary<AssetKey, LinkRootIntent> intents = [];
        foreach (var root in roots)
        {
            bool opaque = XAssetTypeDispatchCatalog.IsNativeNoOp(root.SerializedType);
            if (opaque && root.Intent != LinkRootIntent.OpaqueNative)
                throw new InvalidDataException($"Native no-op root '{root.EntryId}' ({root.SerializedType}) must preserve its opaque stock XAssetHeader word.");
            if (!opaque && root.Intent == LinkRootIntent.OpaqueNative)
                throw new InvalidDataException($"Root '{root.EntryId}' uses opaque-native intent for provider-backed type {root.SerializedType}.");
            if (root.Intent is LinkRootIntent.External or LinkRootIntent.Owned && root.Asset is AssetKey key &&
                !intents.TryAdd(key, root.Intent) && intents[key] != root.Intent)
                throw new InvalidDataException($"Roots for {key} cannot mix {intents[key]} and {root.Intent} intent.");
        }
    }

    private sealed class Graph
    {
        internal readonly ZoneLinkRequest Input;
        internal readonly Node?[] Nodes;
        internal readonly int[] Order;
        private readonly Resolver resolver;
        private readonly Dictionary<AssetDependency, Node> targets = [];
        private readonly Dictionary<Node, int> positions = [];
        private IReadOnlyList<LinkRoot> Roots => Input.Roots;

        internal Graph(ZoneLinkRequest request, bool impactOnly = false)
        {
            Input = request;
            if (!impactOnly) CheckIntents(Roots);
            resolver = new(request);
            Nodes = Roots.Select(resolver.Root).ToArray();
            Order = Enumerable.Range(0, Nodes.Length).ToArray();
            foreach (var node in Nodes)
                if (node != null) resolver.Claim(node);
            if (!impactOnly) Discover(Nodes);

            foreach (int i in Order)
            {
                if (Nodes[i] is not Node node || positions.TryAdd(node, i) || impactOnly) continue;
                string first = Roots[positions[node]].EntryId;
                throw new InvalidDataException($"Roots '{first}' and '{Roots[i].EntryId}' both select provider {node.Key}. Canonical root rows must each own a distinct inline provider definition.");
            }
        }

        // Name-only edges may resolve, but never pull a provider body into the zone.
        private void Discover(IEnumerable<Node?> seeds, Action<Node>? onImpactDependency = null)
        {
            HashSet<Node> found = [];
            HashSet<LinkStorageSymbol> storage = [];
            foreach (var start in seeds)
                if (start != null) Follow(start);

            void Follow(Node item)
            {
                if (!found.Add(item)) return;
                item.Plan.VisitReferences(edge =>
                {
                    var next = resolver.Find(item, edge, true)!;
                    targets.TryAdd(edge, next);
                    onImpactDependency?.Invoke(next);
                    Follow(next);
                }, edge =>
                {
                    if (onImpactDependency == null && resolver.Find(item, edge, false) is Node target)
                        targets.TryAdd(edge, target);
                }, _ => { }, storage);
            }
        }

        internal Node Target(Node owner, AssetDependency edge) => targets.GetValueOrDefault(edge) ??
            throw new InvalidDataException($"The precomputed closure has no {edge.FieldPath} edge from {owner.Key} to {edge.Key}.");

        internal ZoneLinkRequest MoveImpactTables(IEnumerable<int> selected)
        {
            var list = Roots.ToList();
            foreach (int index in selected)
            {
                var table = Roots[index];
                var source = Nodes[index] ?? throw new InvalidDataException($"ImpactFx root '{table.EntryId}' has no provider.");
                HashSet<LinkRoot> dependencies = [];
                Discover([source], target =>
                {
                    if (target != source && positions.TryGetValue(target, out int at))
                        dependencies.Add(Roots[at]);
                });
                int last = list.FindLastIndex(dependencies.Contains);
                int current = list.IndexOf(table);
                if (last <= current) continue;
                list.RemoveAt(current);
                list.Insert(last, table);
            }
            return WithOrder(list);
        }

        internal ZoneLinkRequest WithOrder(List<LinkRoot> list) => Roots.SequenceEqual(list) ? Input :
            new(Input.Assets, list, Input.LanguageMask, Input.SelectedLanguageMask, Input.ScriptStrings);

        internal void Schedule(bool project, ISet<AssetKey>? reachableFullProviders = null,
            Action<Node, ScriptStringLinkOperation>? script = null)
        {
            HashSet<Node> started = [], active = [], written = [];
            HashSet<LinkStorageSymbol> storage = [];
            int languageCount = Input.LanguageCount;
            string? languageError = null;
            int next = 0;
            for (int i = 0; i < Nodes.Length; ++i) Append(i);
            if (languageError != null) throw new InvalidDataException(languageError);

            void Append(int root)
            {
                if (Nodes[root] is Node node)
                {
                    if (project && written.Contains(node)) return;
                    Plan(node, root);
                    if (!written.Add(node))
                        throw new InvalidDataException($"Root '{Roots[root].EntryId}' cannot own an inline row because provider {node.Key} was already scheduled.");
                }
                Order[next++] = root;
            }

            void Plan(Node node, int root)
            {
                if (!started.Add(node)) return;
                if (script != null) languageError ??= LanguageError(node, languageCount);
                if (reachableFullProviders != null && !node.Plan.IsReferencePlaceholder)
                    reachableFullProviders.Add(node.Key);
                active.Add(node);
                node.Plan.VisitReferences(dependency =>
                {
                    var child = Target(node, dependency);
                    if (!positions.TryGetValue(child, out int other) || other == root)
                        Plan(child, root);
                    else if (project)
                    {
                        if (active.Contains(child))
                            throw new InvalidDataException($"Native provider roots form a cycle at {child.Key}.");
                        Append(other);
                    }
                    else if (other > root)
                        throw new InvalidDataException($"Root '{Roots[root].EntryId}' reaches provider {child.Key} before its later root '{Roots[other].EntryId}'. Move the dependency root before its owner, or remove it as an explicit root, so every canonical top-level provider row remains inline.");
                }, _ => { }, op => script?.Invoke(node, op), storage);
                active.Remove(node);
            }
        }

        internal void Walk(Action<Node, int>? enter = null,
            Action<Node, ScriptStringLinkOperation>? script = null, bool perAsset = false)
        {
            HashSet<Node> seen = [];
            HashSet<LinkStorageSymbol>? shared = perAsset ? null : [];
            for (int i = 0; i < Order.Length; i++)
                if (Nodes[Order[i]] is Node first) Visit(first, i);

            void Visit(Node node, int row)
            {
                if (!seen.Add(node)) return;
                enter?.Invoke(node, row);
                node.Plan.VisitReferences(dependency => Visit(Target(node, dependency), row), _ => { },
                    op => script?.Invoke(node, op), shared);
            }
        }

        private static string? LanguageError(Node node, int count) =>
            node.Plan is SoundLinkPlan { RequiredLanguageCount: { } required } && required != count
                ? $"Sound provider {node.Key} requires {required} SoundFile row(s) per alias, but the zone language count is {count}."
                : null;

        internal void CheckProjectedPublication(Action<Node, ScriptStringLinkOperation>? collect = null)
        {
            int count = Input.LanguageCount;
            var rows = new int[Order.Length];
            for (int i = 0; i < Order.Length; i++) rows[Order[i]] = i;
            string? languageError = null;
            Walk((node, row) =>
            {
                if (positions.TryGetValue(node, out int pos) && rows[pos] > row)
                    throw new InvalidDataException($"Asset row root '{Roots[Order[row]].EntryId}' reaches provider {node.Key} before its later root '{Roots[pos].EntryId}'. The stock-compatible profile requires every XAsset row to own an inline provider definition.");
                // Standalone projection checks publication only. A full link reports language errors afterwards.
                if (collect != null) languageError ??= LanguageError(node, count);
            }, collect);
            if (languageError != null) throw new InvalidDataException(languageError);
        }
    }

    public static ZoneLinkRequest ProjectDependencyRootOrder(ZoneLinkRequest request,
        ISet<AssetKey>? reachableFullProviders = null)
    {
        var graph = new Graph(request);
        graph.Schedule(true, reachableFullProviders);
        graph.CheckProjectedPublication();
        return graph.WithOrder(graph.Order.Select(i => request.Roots[i]).ToList());
    }

    // Authored ImpactFx roots follow their explicit native provider dependencies.
    // Other roots keep their relative order.
    public static ZoneLinkRequest ProjectImpactFxRootOrder(ZoneLinkRequest request, IReadOnlySet<AssetKey> authoredImpactFx)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(authoredImpactFx);
        if (authoredImpactFx.Count == 0) return request;
        List<int> indices = [];
        for (int i = 0; i < request.Roots.Count; i++)
            if (request.Roots[i] is { Intent: LinkRootIntent.Owned, SerializedType: XAssetType.ImpactFx, Asset: { } key }
                && authoredImpactFx.Contains(key))
                indices.Add(i);
        return indices.Count == 0 ? request : new Graph(request, true).MoveImpactTables(indices);
    }

    private static ScriptStringValue[] Strings(Graph graph,
        Dictionary<ScriptStringValue, HashSet<AssetKey>>? users = null, bool projected = false)
    {
        const int fresh = int.MaxValue;
        var rank = new Dictionary<ScriptStringValue, (int Handle, int Ordinal)>();
        void Include(ScriptStringValue key, int handle)
        {
            if (key.Text == null) handle = 0;
            if (!rank.TryGetValue(key, out var entry)) rank.Add(key, (handle, rank.Count));
            else if (entry.Handle == fresh && handle != fresh) rank[key] = (handle, entry.Ordinal);
        }

        void Collect(Node asset, ScriptStringLinkOperation op)
        {
            var value = new ScriptStringValue(op.Text);
            Include(value, op.Handle.IsNull ? fresh : op.Handle.Value);
            if (users == null) return;
            if (!users.TryGetValue(value, out var set)) users[value] = set = [];
            set.Add(asset.Key);
        }

        if (users != null) graph.Walk(script: Collect, perAsset: true);
        else if (projected) graph.CheckProjectedPublication(Collect);
        else graph.Schedule(false, script: Collect);

        foreach (var text in graph.Input.ScriptStrings) Include(new(text), fresh);
        if (rank.Count - (rank.ContainsKey(new(null)) ? 1 : 0) > ushort.MaxValue)
            throw new InvalidDataException("The selected asset graph exceeds the 16-bit script-string handle range.");
        return rank.OrderBy(pair => pair.Value).Select(pair => pair.Key).ToArray();
    }

    public IReadOnlyList<ZoneScriptStringRow> InspectScriptStrings(ZoneLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var graph = new Graph(request);
        graph.Schedule(false);
        Dictionary<ScriptStringValue, HashSet<AssetKey>> users = [];
        var values = Strings(graph, users);
        var rows = new ZoneScriptStringRow[values.Length];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = new(i, values[i].Text, users.GetValueOrDefault(values[i])?.Count ?? 0);
        return Array.AsReadOnly(rows);
    }

    private static LinkStorageSymbol StringTable(ScriptStringValue[] values)
    {
        return LinkStorageSymbol.SourceBytes(XFileBlockType.LARGE, new byte[values.Length * 4], 4, Entries);

        IEnumerable<LinkOperation> Entries(LinkStorageSymbol owner)
        {
            for (int i = 0; i < values.Length; ++i)
            {
                if (values[i].Text is not string text) continue;
                var path = $"XAssetList.ScriptStrings[{i}]";
                var value = LinkStorageSymbol.CString(text, path);
                yield return new XStringLinkOperation(new(owner, 4 * i), LinkStorageView.Whole(value), true, path);
            }
        }
    }

    public ZoneLinkResult Link(ZoneLinkRequest request, Action<LinkRoot, Ps3ZoneMemory>? measureRoot = null,
        bool projectDependencyRootOrder = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var graph = new Graph(request);
            if (projectDependencyRootOrder) graph.Schedule(true);
            return Serialize(graph, Strings(graph, projected: projectDependencyRootOrder), measureRoot);
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or InvalidDataException
            or InvalidOperationException or NotSupportedException or OverflowException)
        {
            return ZoneLinkResult.Failure(error.Message);
        }
    }

    private static ZoneLinkResult Serialize(Graph graph, ScriptStringValue[] strings,
        Action<LinkRoot, Ps3ZoneMemory>? measureRoot)
    {
        const XFileBlockType large = XFileBlockType.LARGE;
        var request = graph.Input;
        var writer = new ZoneEmissionWriter();
        if (writer.ReserveSource(XFile.SerializedSize) != 0)
            throw new InvalidOperationException("XFile header was not emitted at source offset zero.");

        void CountAndPointer(int count)
        {
            writer.WriteInt32(count);
            writer.WriteInt32(count > 0 ? -1 : 0);
        }
        int count = request.Roots.Count;
        CountAndPointer(strings.Length);
        CountAndPointer(count);

        var indices = new Dictionary<ScriptStringValue, ushort>(strings.Length);
        for (int i = 0; i < strings.Length; i++) indices.Add(strings[i], checked((ushort)i));
        var storage = new LinkStorageEmissionState(writer, indices);
        if (strings.Length > 0) storage.EmitDetached(StringTable(strings), "XAssetList.ScriptStrings");

        Dictionary<Node, XBlockAddress> published = [];
        SortedDictionary<uint, List<DbHeaderImageStreamEntry>> streams = [];
        for (int i = 0; i < DbLanguageMask.BitCount; i++)
        {
            uint mask = 1u << i;
            if ((request.LanguageMask & mask) != 0) streams.Add(mask, []);
        }

        if (count > 0)
        {
            var table = writer.Allocate(large, checked(8 * count), 4);
            int source = writer.PatchPosition;
            foreach (int index in graph.Order)
            {
                var root = request.Roots[index];
                writer.WriteInt32((int)root.SerializedType);
                writer.WriteInt32(root.OpaqueHeader ?? 0);
            }
            Func<XFileBlockType, int> position = writer.GetPosition;
            Ps3ZoneMemory previous = measureRoot is null ? default : Ps3ZoneMemory.MeasurePersistent(position);
            for (int i = 0; i < count; ++i)
            {
                int index = graph.Order[i];
                if (graph.Nodes[index] is not Node provider) continue;
                int cell = 8 * i + 4;
                Publish(provider, new(large, checked(table.Offset + cell)), checked(source + cell));
                if (measureRoot is null) continue;
                Ps3ZoneMemory current = Ps3ZoneMemory.MeasurePersistent(position);
                measureRoot(request.Roots[index], current - previous);
                previous = current;
            }
        }

        uint size = checked((uint)(writer.SourceLength - XFile.SerializedSize));
        var blocks = writer.GetBlockSizes();
        writer.PatchUInt32(0, size);
        writer.PatchUInt32(4, 0);
        for (int i = 0; i < blocks.Length; ++i) writer.PatchUInt32(8 + 4 * i, blocks[i]);
        var file = new XFile(size, 0, blocks);
        return ZoneLinkResult.Success(writer.CompletePadded(65536), file, request.LanguageMask,
            request.SelectedLanguageMask, streams.Select((group, i) => new DbHeaderImageStreamLanguageTable(i, group.Key, group.Value)));

        void Publish(Node node, XBlockAddress cell, int at)
        {
            if (published.TryGetValue(node, out var earlier))
            {
                writer.PatchInt32(at, XPointerCodec.Encode(earlier));
                return;
            }
            // A TEMP cell expires with its owner, so publish through a durable insert slot.
            published[node] = cell.BlockType switch
            {
                large => cell,
                XFileBlockType.TEMP => writer.Allocate(large, 4, 4),
                _ => throw new InvalidDataException($"Provider cells in {cell.BlockType} are not supported by the current schema plans.")
            };
            writer.PatchInt32(at, cell.BlockType == large ? -1 : -2);
            if (node.Plan is GfxImageLinkPlan { StreamReferences.Count: > 0 } image)
            {
                var byMask = image.StreamReferences.ToDictionary(reference => reference.LanguageMask);
                if (byMask.Count != streams.Count || !streams.Keys.All(byMask.ContainsKey))
                    throw new InvalidDataException($"Streamed GfxImage provider {node.Key} does not carry exactly the zone's requested language tables.");
                foreach (var (mask, rows) in streams)
                    foreach (var reference in byMask[mask].References)
                        rows.Add(reference.Entry);
            }
            node.Plan.Emit(new LinkEmissionContext(storage,
                (edge, address, offset) => Publish(graph.Target(node, edge), address, offset)));
        }
    }
}
