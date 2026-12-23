using System.Security.Cryptography;
using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using Item = IW4.Studio.Documents.AssetPackageImportItem;
using Status = IW4.Studio.Documents.AssetPackageStatus;

namespace IW4.Studio.Documents;

public sealed partial class FastFileEditingSession
{
    void RequirePackageRevision(long revision)
    {
        ThrowIfDisposedCore();
        if (revision != _revision.Revision)
            throw new InvalidOperationException("The target changed. Open the package preview again.");
    }

    IReadOnlyList<AssetPackageZone> CheckPackage(AssetPackageImportPreview preview, CancellationToken token = default)
    {
        RequirePackageRevision(preview.Revision);
        if (preview.DocumentId != Document.DocumentId)
            throw new InvalidOperationException("Open the package preview in this fastfile first.");
        var zones = preview.Packages;
        token.ThrowIfCancellationRequested();
        return zones;
    }

    static Dictionary<AssetKey, BaseAsset> PackageAssets(AssetPackageZone package)
    {
        Dictionary<AssetKey, BaseAsset> values = [];
        foreach (var slot in package.Zone.Context.AssetPool.Slots)
        foreach (var provider in slot.Providers)
            if (!provider.IsReferencePlaceholder) values.TryAdd(PackageKey(provider.AssetType, provider.Name), provider.Asset);
        return values;
    }

    // Fingerprint one native definition with symbolic external children so a
    // changed child does not make every referring parent appear changed.
    byte[] PackageFingerprint(LinkAssetPool originalPool, LinkAssetProvider provider, BaseAsset definition,
        LoadedXZone? owner, uint languageMask)
    {
        var key = provider.Key;
        Dictionary<AssetKey, XAssetType> names = [];
        foreach (var dependency in provider.CaptureDependencies(default))
            names.TryAdd(PackageKey(dependency.Type, dependency.Name), dependency.Type);
        names.Remove(key);
        List<LinkRoot> list = [];
        foreach (var (child, type) in names.OrderBy(pair => pair.Value)
            .ThenBy(pair => pair.Key.NormalizedName, StringComparer.Ordinal))
        {
            if (!ZoneLinker.SupportsExternalReference(type)) continue;
            var name = child.NormalizedName;
            list.Add(new($"ref-{type}-{name}", type, LinkRootIntent.External, child, "," + name, null));
        }
        list.Add(new("owned", provider.SerializedType, LinkRootIntent.Owned, key, provider.OriginalSerializedName, null));
        var one = originalPool.ForKeys([key]);
        ReadOnlyMemory<byte>? images = null, sounds = null;
        if (definition is GfxImageAsset or SoundAliasListAsset)
        {
            var source = CreateAssetPackageSource(key, definition, owner);
            var streams = NativeStreamPackageBuilder.Build([new(key, definition, owner, source)], languageMask);
            images = streams.ImagePackage;
            sounds = streams.SoundPackage;
            if (streams.Sources.Count > 0) one = one.WithoutProviders([key]).WithHighestPrecedenceProviders(streams.Sources);
        }
        var plan = ZoneLinker.ProjectDependencyRootOrder(new(one, list, languageMask, languageMask & (0u - languageMask), []));
        var result = new ZoneLinker().Link(plan);
        if (!result.Succeeded) throw new InvalidDataException(string.Join(Environment.NewLine, result.Errors));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(result.DecodedBytes!.Value.Span);
        if (images.HasValue) hash.AppendData(images.Value.Span);
        if (sounds.HasValue) hash.AppendData(sounds.Value.Span);
        return hash.GetHashAndReset();
    }

    public AssetPackageImportPreview PreviewAssetPackageImport(Stream source, CancellationToken token = default)
        => PreviewAssetPackageImport([("", source)], token);

    public AssetPackageImportPreview PreviewAssetPackageImport(
        IReadOnlyList<(string Name, Stream Source)> sources, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count < 1) throw new ArgumentException("Choose at least one package.", nameof(sources));
        token.ThrowIfCancellationRequested();
        var version = Revision;
        var graph = BuildAssetDependencyIndex(token);
        ZoneLinkRequest target;
        ILookup<AssetKey, WorkspaceAssetCatalogEntry> destinations;
        lock (_gate)
        {
            RequirePackageRevision(version);
            target = _revision.LinkRequest;
            destinations = Document.Rows.Where(entry => entry.NormalizedName != null)
                .ToLookup(entry => PackageKey(entry.AssetType, entry.NormalizedName!));
        }
        var existing = PackageInventory(target.Assets);
        static AssetPackageRoot Shape(LinkRoot root) => new(root.SerializedType, null, root.Intent, root.OpaqueHeader);
        Dictionary<AssetPackageRoot, int> CountRows(ZoneLinkRequest request) =>
            request.Roots.Where(root => !root.Asset.HasValue).CountBy(Shape).ToDictionary();
        static bool Consume(Dictionary<AssetPackageRoot, int> counts, AssetPackageRoot row)
        {
            if (counts.GetValueOrDefault(row) == 0) return false;
            counts[row]--;
            return true;
        }
        var available = CountRows(target);
        List<AssetPackageZone> zones = [];
        List<AssetPackageRoot> selection = [];
        List<Item> results = [];
        Dictionary<AssetKey, (int, string)> index = [];
        string? profile = null;

        byte[] Signature(Item item) => PackageFingerprint(item.SourcePackage.Request.Assets, item.Provider!,
            item.Definition!, item.SourcePackage.Zone, target.LanguageMask);

        void Merge(AssetKey key, string file, Item next)
        {
            if (index.TryAdd(key, (results.Count, file)))
            {
                results.Add(next);
                return;
            }
            var (i, prior) = index[key];
            var old = results[i];
            if (old.Row is { Status: Status.Blocked, IsMissingDependency: false }) return;
            bool had = old.Definition != null, has = next.Definition != null;
            if (old.Row.Type != next.Row.Type || had && has && !Signature(old).SequenceEqual(Signature(next)))
            {
                var blocked = old.Row with {
                    Detail = $"{prior} and {file} specify different content. Import them separately.",
                    IsMissingDependency = false, CanReplace = false, Status = Status.Blocked
                };
                results[i] = old with { Row = blocked };
            }
            else if (has != had ? has : old.Root == null && next.Root != null ||
                old.Row.Status == Status.Reuse && next.Row.Status == Status.Add)
            {
                results[i] = next;
                index[key] = (i, file);
            }
        }

        void Load(string file, Stream source)
        {
            var zone = new AssetPackageZone(source, token, out var selectedRoots, out var members);
            zones.Add(zone);
            selection.AddRange(selectedRoots);
            var prefix = sources.Count > 1 ? file + ": " : "";
            var request = zone.Request;
            var providers = PackageInventory(request.Assets);
            var inventory = members.ToDictionary(member => PackageKey(member.Type, member.WireName));
            var roots = request.Roots.Where(root => root.Asset != null).ToDictionary(root => root.Asset!.Value);
            foreach (var (key, provider) in providers)
            {
                if (!PackageMatches(inventory.GetValueOrDefault(key), provider))
                    throw new InvalidDataException($"The package inventory does not match the native provider for {key}.");
                foreach (var dependency in provider.CaptureDependencies(token))
                    if (!inventory.ContainsKey(PackageKey(dependency.Type, dependency.Name)))
                        throw new InvalidDataException($"The package does not declare {dependency.Type} '{dependency.Name}' used by {key}.");
            }
            HashSet<AssetKey> selected = [];
            var counts = CountRows(request);
            foreach (var root in selectedRoots)
            {
                if (root.WireName == null)
                {
                    if (!Consume(counts, root))
                        throw new InvalidDataException("A selected structural row is absent from the package fastfile.");
                    continue;
                }
                var key = PackageKey(root.Type, root.WireName);
                if (!selected.Add(key) || !roots.TryGetValue(key, out var row) || row.SerializedType != root.Type
                    || root.Intent == LinkRootIntent.Owned && row.Intent != LinkRootIntent.Owned)
                    throw new InvalidDataException($"Selected root {key} does not match the package fastfile.");
            }
            if (counts.Values.Any(count => count > 0))
                throw new InvalidDataException("The package contains undeclared structural rows.");
            var assets = PackageAssets(zone);
            if (profile == null && !Workspace.IsBlank && Workspace.ZonePlanProfileName == null && members.Any(member => !member.Included))
            {
                try { profile = FastFileOpenProfiles.ResolveForTarget(Workspace.SourcePath); }
                catch (NotSupportedException) { }
            }

            Item Compare(AssetKey key, AssetPackageMember member)
            {
                var provider = providers.GetValueOrDefault(key);
                var root = roots.GetValueOrDefault(key);
                var def = assets.GetValueOrDefault(key);
                if (member.Included && (def == null || provider?.IsReferencePlaceholder != false))
                    throw new InvalidDataException($"The package lacks its declared content for {key}.");
                var matches = destinations[key].Take(2).ToArray();
                var row = matches.FirstOrDefault();
                var active = graph.EffectiveEntry(key);
                var dest = row ?? active;
                var prev = existing.GetValueOrDefault(key);
                if (prev?.IsReferencePlaceholder == true) prev = null;
                Item Show(Status status, string detail, bool missing = false, IReadOnlyList<string>? consumers = null) =>
                    new(new AssetPackageRow(key, member.Type, member.WireName, status, prefix + detail, consumers ?? [],
                        status == Status.Conflict) { IsMissingDependency = missing }, root, provider, def, dest, zone);
                try
                {
                    if (matches.Length > 1) return Show(Status.Blocked, "Multiple destination rows have this name.");
                    if (prev != null && prev.SerializedType != member.Type)
                        return Show(Status.Blocked, "The destination uses a different serialized type for this asset family.");
                    if (!member.Included)
                    {
                        if (prev == null && active?.HasDefinition != true)
                            return Show(Status.Blocked, profile == null ?
                                "Import the package that defines this asset first, or include its definition in the source package." :
                                "Choose Load dependencies to look for this asset in the destination’s fastfiles.", true);
                        return root?.Intent == LinkRootIntent.External && row == null && prev == null
                            ? Show(Status.Add, "Add a reference to the existing provider")
                            : Show(Status.Reuse, "Required dependency resolved in destination");
                    }
                    if (prev == null)
                        return row != null
                            ? Show(Status.Conflict, "The destination contains an external reference. Replace to install the definition.")
                            : Show(Status.Add, root == null ? "Include with its owner" : "Add to this fastfile");
                    var (value, owner) = ResolveAssetPackageAsset(key, dest, true);
                    if (value == null) return Show(Status.Blocked, "The destination definition is unavailable.");
                    if (!PackageFingerprint(target.Assets, prev, value, owner, target.LanguageMask)
                        .SequenceEqual(PackageFingerprint(request.Assets, provider!, def!, zone.Zone, target.LanguageMask)))
                        return Show(Status.Conflict, "Different content in destination",
                            consumers: graph.UsedBy(key).Select(usage => $"{usage.AssetType} - {usage.Name}").ToArray());
                    return selected.Contains(key) && root?.Intent == LinkRootIntent.Owned && row == null
                        ? Show(Status.Add, "Register the selected embedded asset as a root")
                        : Show(Status.Reuse, "Matching content in destination");
                }
                catch (Exception error) when (error is ArgumentException or OverflowException or InvalidDataException or NotSupportedException)
                {
                    return Show(Status.Blocked, error.Message);
                }
            }

            lock (_gate)
            {
                RequirePackageRevision(version);
                foreach (var (key, member) in inventory)
                {
                    token.ThrowIfCancellationRequested();
                    Merge(key, file, Compare(key, member));
                }
                foreach (var row in request.Roots.Where(root => !root.Asset.HasValue))
                {
                    var status = Consume(available, Shape(row)) ? Status.Reuse : Status.Add;
                    var title = row.OpaqueHeader is int bits ? $"0x{bits:X8}" : "Null row";
                    results.Add(new(new(null, row.SerializedType, title, status, prefix + "Preserve the serialized row", []),
                        row, null, null, null, zone));
                }
            }
        }

        try
        {
            foreach (var part in sources)
            {
                token.ThrowIfCancellationRequested();
                try { Load(part.Name, part.Source); }
                catch (Exception error) when (sources.Count > 1 &&
                    error is ArgumentException or IOException or OverflowException or NotSupportedException or InvalidDataException)
                {
                    throw new InvalidDataException($"{part.Name}: {error.Message}", error);
                }
            }
            return new(Document.DocumentId, version, [.. zones], results.AsReadOnly(), graph, profile, selection.AsReadOnly());
        }
        catch
        {
            foreach (var zone in zones) zone.Dispose();
            throw;
        }
    }

    public IReadOnlyList<AssetPackageRow> LoadAssetPackageDependencies(
        AssetPackageImportPreview preview, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var plan = preview.DependencyProfile ?? throw new InvalidOperationException(
            "This destination has no additional dependency load plan.");
        lock (_gate)
        {
            CheckPackage(preview, token);
            if (!preview.CanLoadDependencies) return preview.Rows;
        }
        var loader = new FastFileDocumentService(_ => token.ThrowIfCancellationRequested());
        using var workspace = loader.Open(new(Workspace.SourcePath, new ZonePlan(plan)));
        var zones = workspace.ActiveZones.Where(zone => !zone.IsTarget)
            .ToDictionary(zone => zone.LoadResult.Context.ZoneOwner, zone => Path.GetFileName(zone.PhysicalPath));
        Dictionary<(XAssetType, AssetKey), string?> names = [];
        foreach (var slot in workspace.LoadedZone.Context.AssetPool.Slots)
        {
            var provider = slot.ActiveProvider;
            if (!provider.IsReferencePlaceholder && zones.TryGetValue(provider.Owner, out var name))
                names.TryAdd((provider.AssetType, PackageKey(provider.AssetType, provider.Name)), name);
        }

        Item Resolve(Item value)
        {
            var row = value.Row;
            if (!row.IsMissingDependency || row.Key is not {} key) return value;
            var file = names.GetValueOrDefault((row.Type, key));
            bool add = value.Root?.Intent == LinkRootIntent.External && value.Destination?.TargetRowIdentity == null;
            var replacement = file != null
                ? row with { IsMissingDependency = false, Status = add ? Status.Add : Status.Reuse,
                    Detail = add ? $"Add a reference to {file}" : $"Supplied by {file}" }
                : row with { Detail = "The destination’s loaded fastfiles do not define this asset. Import its defining package first, or include it in the source package." };
            return value with { Row = replacement };
        }
        lock (_gate)
        {
            CheckPackage(preview, token);
            preview.UpdateItems(preview.Items.Select(Resolve).ToArray());
            return preview.Rows;
        }
    }

    public int ImportAssetPackage(AssetPackageImportPreview preview,
        IReadOnlyDictionary<AssetKey, AssetPackageConflictChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(choices);
        int count;
        lock (_gate) count = ApplyPackage(preview, choices);
        if (count > 0)
        {
            NotifyTargetRowsChanged();
            AppliedAssetsChanged?.Invoke(this, EventArgs.Empty);
        }
        return count;
    }

    int ApplyPackage(AssetPackageImportPreview preview, IReadOnlyDictionary<AssetKey, AssetPackageConflictChoice> choices)
    {
        var packages = CheckPackage(preview);
        var current = _revision.LinkRequest;
        var roots = current.Roots.ToList();
        Dictionary<AssetKey, int> positions = [];
        for (int i = 0; i < roots.Count; ++i)
            if (roots[i].Asset is {} key) positions.TryAdd(key, i);
        var full = current.Assets.Providers.Where(provider => !provider.IsReferencePlaceholder).Select(provider => provider.Key).ToHashSet();
        Dictionary<AssetKey, Item> install = [];
        Dictionary<int, Item> edits = [];
        foreach (var item in preview.Items)
        {
            var row = item.Row;
            if (row.Status == Status.Blocked)
                throw new InvalidOperationException($"Resolve {row.Type} {row.Name} before importing. {row.Detail}");
            if (row.Status == Status.Conflict)
            {
                AssetPackageConflictChoice decision = default;
                if (row.Key is null || !choices.TryGetValue(row.Key.Value, out decision) || !Enum.IsDefined(decision))
                    throw new InvalidOperationException($"Choose whether to keep or replace {row.Type} {row.Name}.");
                if (decision == AssetPackageConflictChoice.KeepExisting) continue;
                if (!row.CanReplace) throw new InvalidOperationException($"{row.Key} cannot be replaced.");
            }
            if (row.Key is {} key)
            {
                bool put = item.Definition != null && row.Status != Status.Reuse;
                if (put) install.Add(key, item);
                if (positions.TryGetValue(key, out var i))
                {
                    if (!put) continue;
                    roots[i] = new(roots[i].EntryId, row.Type, LinkRootIntent.Owned, key, item.Provider!.OriginalSerializedName, null);
                    edits[i] = item;
                    continue;
                }
                if (item.Root == null || !put && (item.Definition != null || full.Contains(key) || item.Root.Intent != LinkRootIntent.External))
                    continue;
            }
            else if (row.Status != Status.Add) continue;
            var root = item.Root!;
            if (root.Asset is {} appended) positions.Add(appended, roots.Count);
            edits.Add(roots.Count, item);
            roots.Add(new($"package:{Guid.NewGuid():N}", root.SerializedType, root.Intent, root.Asset,
                root.OriginalSerializedName, root.OpaqueHeader));
        }
        var changes = install.Count + edits.Values.Count(item => item.Row.Key == null || !install.ContainsKey(item.Row.Key.Value));
        if (changes == 0) return 0;

        List<NativeStreamProviderInput> inputs = [];
        foreach (var (key, value) in install)
        {
            if (value.Definition is not (GfxImageAsset or SoundAliasListAsset)) continue;
            var asset = value.Definition;
            var source = value.SourcePackage.Zone;
            inputs.Add(new(key, asset, source, LoadedZoneLinkExtensions.CreateCapturedProviderSource(
                source, asset, asset, value.Provider!.OriginalSerializedName, LinkAssetProviderSourceDisposition.AuthoredDetached)));
        }
        var prior = CurrentSidecars();
        var streams = NativeStreamPackageBuilder.Build(inputs, current.LanguageMask, prior.ImageLength, prior.SoundLength);
        var occupied = current.Assets.Providers.Select(provider => provider.Key).Concat(install.Keys).ToHashSet();
        var parts = install.ToLookup(pair => pair.Value.SourcePackage, pair => pair.Key);
        LinkAssetPool additions = new([]);
        foreach (var src in packages)
        {
            var pool = src.Request.Assets;
            var keys = parts[src].ToHashSet();
            keys.UnionWith(pool.Providers
                .Where(provider => provider.IsReferencePlaceholder && occupied.Add(provider.Key))
                .Select(provider => provider.Key));
            if (keys.Count != 0) additions = additions.WithHighestPrecedencePool(pool.ForKeys(keys));
        }
        if (streams.Sources.Count > 0)
            additions = additions.WithoutProviders(streams.Sources.Select(source => AssetKey.FromDefinition(source.Definition)))
                .WithHighestPrecedenceProviders(streams.Sources);
        LinkAssetPool Merge(LinkAssetPool basis) => basis.WithoutProviders(install.Keys).WithHighestPrecedencePool(additions);
        var candidate = ZoneLinker.ProjectDependencyRootOrder(new(Merge(current.Assets), roots,
            current.LanguageMask, current.SelectedLanguageMask, current.ScriptStrings));
        // Reopen the candidate before publication so its materialized roots
        // bind to the providers chosen in the conflict preview.
        var rebuilt = new AssetPackageZone(PackageBytes(candidate, false), streams.ImagePackage, streams.SoundPackage, prior);
        try
        {
            var rows = candidate.Roots.Zip(rebuilt.Workspace.AssetCatalog.TargetEntries, (root, entry) => (root.EntryId, entry)).ToDictionary();
            var assets = PackageAssets(rebuilt);
            if (!install.Keys.All(assets.ContainsKey))
                throw new InvalidDataException("A selected definition was lost while merging the package.");
            var registry = AssetAuthoringAdapterRegistry.CreateDefault();
            var refresh = edits.Keys.ToHashSet();
            var dirty = install.Where(pair => pair.Value.Row.Status == Status.Conflict).Select(pair => pair.Key).ToHashSet();
            var pending = new Queue<AssetKey>(dirty);
            while (pending.TryDequeue(out var key))
            foreach (var usage in preview.Dependencies.UsedBy(key))
            {
                var dependent = PackageKey(usage.AssetType, usage.Name);
                if (!dirty.Add(dependent)) continue;
                pending.Enqueue(dependent);
                if (positions.TryGetValue(dependent, out var idx) && roots[idx].Intent == LinkRootIntent.Owned &&
                    (!_drafts.TryGetValue(new TargetZoneRowIdentity(Document.DocumentId, idx), out var draft) || !draft.IsChanged))
                    refresh.Add(idx);
            }

            (WorkspaceAssetCatalogEntry, DraftState?) Bind(int i)
            {
                var root = roots[i];
                var row = rows[root.EntryId];
                var dest = root.Intent == LinkRootIntent.External ? edits.GetValueOrDefault(i)?.Destination : null;
                var resolved = dest?.HasDefinition == true;
                var entry = new WorkspaceAssetCatalogEntry(new TargetZoneRowIdentity(Document.DocumentId, i),
                    resolved ? WorkspaceAssetOrigin.TargetResolvedReference : row.Origin, row.Access,
                    resolved ? WorkspaceAssetContentSource.ResolvedProvider : row.ContentSource,
                    row.AssetType, row.OriginalName, row.NormalizedName, dest?.Definition ?? row.Definition,
                    row.RawHeader, row.HeaderKind, dest?.ResolvedProvider, dest?.ProviderZone);
                if (root.Intent != LinkRootIntent.Owned || entry.Definition == null ||
                    !registry.TryGetAdapter(entry.AssetType, out var adapter) && entry.AssetType != XAssetType.Techset)
                    return (entry, null);
                return (entry, new DraftState(entry, adapter ?? registry.AdapterForNewDefinition(entry.Definition)));
            }
            var bindings = refresh.Order().Select(Bind).ToArray();
            Publish(Merge(_authoredAssets), roots, publishedProviderKeys: install.Keys, validateRootOrder: true);
            if (install.Count > 0)
            {
                _packageZones.Add(rebuilt);
                _nativeStreamPackageBase = rebuilt.Sidecars;
            }
            foreach (var (entry, draft) in bindings)
            {
                var id = entry.TargetRowIdentity!.Value;
                if (id.SerializedIndex >= Document.Rows.Count)
                {
                    Document.AppendPackageRow(entry);
                    _addedRows.Add(id, _revision.Revision);
                }
                else
                {
                    Document.ReplaceRow(id, entry);
                    if (edits.ContainsKey(id.SerializedIndex) && !_addedRows.ContainsKey(id) && !_addedReferenceRows.ContainsKey(id))
                        _promotedReferenceRows.TryAdd(id, _revision.Revision);
                }
                if (draft == null) _drafts.Remove(id);
                else _drafts[id] = draft;
            }
            foreach (var installed in install.Keys)
            {
                _packageDefinitions[installed] = assets[installed];
                _packageDefinitionOwners[installed] = rebuilt.Zone;
                if (!positions.ContainsKey(installed)) _changedPackageProviders.Add(installed);
            }
            if (install.Count > 0)
            {
                foreach (var pair in assets)
                    if (pair.Value is GfxImageAsset or SoundAliasListAsset && _packageDefinitions.ContainsKey(pair.Key))
                        _packageStreamOwners.AddOrUpdate(pair.Value, rebuilt.Zone);
            }
            RebuildChangeSet();
            return changes;
        }
        finally
        {
            if (!_packageZones.Contains(rebuilt)) rebuilt.Dispose();
        }
    }
}
