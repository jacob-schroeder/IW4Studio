using System.Runtime.CompilerServices;
using IW4.Game.Assets;
using IW4.Game.Assets.Menu;
using IW4.Game.Assets.XAnim;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using Status = IW4.Studio.Documents.AssetPackageStatus;

namespace IW4.Studio.Documents;

public sealed partial class FastFileEditingSession
{
    readonly Dictionary<AssetKey, BaseAsset> _packageDefinitions = new();
    readonly Dictionary<AssetKey, LoadedXZone> _packageDefinitionOwners = new();
    readonly List<AssetPackageZone> _packageZones = new();
    readonly HashSet<AssetKey> _changedPackageProviders = new();
    readonly ConditionalWeakTable<BaseAsset, LoadedXZone> _packageStreamOwners = new();
    readonly ConditionalWeakTable<LoadedXZone, Dictionary<AssetKey, BaseAsset>> _additionalPackageOriginals = new();
    Dictionary<AssetKey, List<(BaseAsset Definition, LoadedXZone Owner)>>? _physicalPackageDefinitions;
    long _packageRowEntryRevision = -1;
    Dictionary<AssetKey, WorkspaceAssetCatalogEntry> _packageRowEntries = new();

    internal LoadedXZone? FindPackageStreamOwner(BaseAsset asset) =>
        _packageStreamOwners.TryGetValue(asset, out var zone) ? zone : null;

    static AssetKey PackageKey(XAssetType type, string name) => AssetPackageArchive.Identity(type, name);

    static IEnumerable<BaseAsset> PackageRegistrations(LoadedXZone z) =>
        (z.Observation?.Events ?? []).OfType<ZoneProviderRegistered>()
            .Select(e => e.Provider).Where(a => a.SerializedAssetName != null);

    Dictionary<AssetKey, List<(BaseAsset Definition, LoadedXZone Owner)>> PhysicalDefinitions()
    {
        if (_physicalPackageDefinitions is {} cache) return cache;
        Dictionary<AssetKey, List<(BaseAsset, LoadedXZone)>> result = [];
        foreach (var slot in Workspace.LoadedZones)
        foreach (var asset in PackageRegistrations(slot.LoadResult))
        {
            AssetKey key;
            try { key = AssetKey.FromDefinition(asset); }
            catch (ArgumentException) { continue; }
            if (!result.TryGetValue(key, out var list)) result[key] = list = [];
            list.Add((asset, slot.LoadResult));
        }
        return _physicalPackageDefinitions = result;
    }

    BaseAsset? OriginalFor(LoadedXZone owner, AssetKey key)
    {
        var captured = PhysicalDefinitions().GetValueOrDefault(key)?
            .FirstOrDefault(x => ReferenceEquals(owner, x.Owner)).Definition;
        return captured ?? _additionalPackageOriginals.GetValue(owner, z =>
            PackageRegistrations(z).DistinctBy(AssetKey.FromDefinition).ToDictionary(AssetKey.FromDefinition))
            .GetValueOrDefault(key);
    }

    LinkAssetProviderSource CreateAssetPackageSource(AssetKey key, BaseAsset definition, LoadedXZone? owner)
    {
        if (owner == null || definition.SerializedAssetType == XAssetType.XModelSurfs)
            return new LinkAssetProviderSource(definition).AsAuthoredDetached();
        bool original = PhysicalDefinitions().GetValueOrDefault(key)?.Any(x =>
            ReferenceEquals(definition, x.Definition) && ReferenceEquals(owner, x.Owner)) == true;
        return LoadedZoneLinkExtensions.CreateCapturedProviderSource(owner, definition,
            original ? definition : OriginalFor(owner, key) ?? definition,
            definition.SerializedAssetName, LinkAssetProviderSourceDisposition.AuthoredDetached);
    }

    LoadedXZone? OwnerFor(BaseAsset definition, AssetKey key)
    {
        if (ReferenceEquals(_packageDefinitions.GetValueOrDefault(key), definition)
            && _packageDefinitionOwners.TryGetValue(key, out var zone)) return zone;
        return PhysicalDefinitions().GetValueOrDefault(key)?
            .FirstOrDefault(x => ReferenceEquals(definition, x.Definition)).Owner;
    }

    Dictionary<AssetKey, WorkspaceAssetCatalogEntry> CurrentPackageRowEntries()
    {
        if (_packageRowEntryRevision != _revision.Revision)
        {
            var index = new Dictionary<AssetKey, WorkspaceAssetCatalogEntry>();
            foreach (var r in Document.Rows)
                if (r is { Origin: WorkspaceAssetOrigin.TargetOwnedDefinition, NormalizedName: {} name, HasDefinition: true })
                    index.TryAdd(PackageKey(r.AssetType, name), r);
            _packageRowEntries = index;
            _packageRowEntryRevision = _revision.Revision;
        }
        return _packageRowEntries;
    }

    BaseAsset CurrentPackageDefinitionForRow(WorkspaceAssetCatalogEntry entry)
    {
        if (entry.TargetRowIdentity is {} id && _drafts.TryGetValue(id, out var draft) && draft.IsChanged)
            return draft.CreateCurrentDefinition();
        return entry.Definition ?? throw new InvalidDataException("A selected asset row has no semantic definition.");
    }

    BaseAsset? ResolveAssetPackageDefinition(AssetKey key, WorkspaceAssetCatalogEntry? selection = null, bool preferTarget = true)
        => ResolveAssetPackageAsset(key, selection, preferTarget).Definition;

    LoadedXZone? ResolveAssetPackageOwner(AssetKey key, WorkspaceAssetCatalogEntry? selection = null, bool preferTarget = true)
        => ResolveAssetPackageAsset(key, selection, preferTarget).Owner;

    (BaseAsset? Definition, LoadedXZone? Owner) ResolveAssetPackageAsset(
        AssetKey key, WorkspaceAssetCatalogEntry? selection, bool preferTarget)
    {
        (BaseAsset, LoadedXZone?) Local(WorkspaceAssetCatalogEntry row, bool explicitRow)
        {
            var value = CurrentPackageDefinitionForRow(row);
            var source = _packageDefinitionOwners.GetValueOrDefault(key) ?? OwnerFor(row.Definition ?? value, key);
            if (explicitRow && source == null && !Workspace.IsBlank &&
                PhysicalDefinitions().GetValueOrDefault(key)?.Any(x => ReferenceEquals(Workspace.LoadedZone, x.Owner)) == true)
                source = Workspace.LoadedZone;
            return (value, source);
        }
        if (selection?.TargetRowIdentity is {} id)
        {
            if (!Document.TryGetRow(id, out WorkspaceAssetCatalogEntry? row) || !ReferenceEquals(selection, row))
                throw new InvalidOperationException("The selected row no longer belongs to this target.");
            if (selection.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition) return Local(selection, true);
        }
        if (selection?.DependencyIdentity is {} dep)
        {
            if (dep.DocumentId != Document.DocumentId)
                throw new InvalidOperationException("The selected provider belongs to another target.");
            if (!preferTarget && selection.Definition is {} chosen && !IsReferenceProvider(chosen))
                return (_providerDrafts.TryGetValue(dep, out var edit) && IsCurrentProviderDraft(edit)
                    ? edit.CreateCurrentDefinition() : chosen, OwnerFor(chosen, key));
        }
        if (CurrentPackageRowEntries().TryGetValue(key, out var entry)) return Local(entry, false);
        if (_packageDefinitions.TryGetValue(key, out var installed))
            return (installed, _packageDefinitionOwners.GetValueOrDefault(key));
        foreach (var group in _compiledAuxiliaryProviders.Values)
            if (group.TryGetValue(key, out var extra) && !IsReferenceProvider(extra))
                return (extra, OwnerFor(extra, key));

        bool Full(LinkAssetProvider p) => !p.IsReferencePlaceholder && key == p.Key;
        if (preferTarget && !_maskedTargetBaseProviderKeys.Contains(key)
            && _revision.LinkRequest.Assets.Providers.Any(Full) && _targetBaseAssets.Providers.Any(Full)
            && PhysicalDefinitions().TryGetValue(key, out var choices))
        {
            var pair = choices.FirstOrDefault(x => ReferenceEquals(Workspace.LoadedZone, x.Owner));
            if (pair.Definition != null) return pair;
        }
        if (selection?.Definition is {} known && !IsReferenceProvider(known))
            return (known, OwnerFor(known, key));
        return PhysicalDefinitions().GetValueOrDefault(key)?.FirstOrDefault(x => !IsReferenceProvider(x.Definition))
            ?? default;
    }

    static Dictionary<AssetKey, LinkAssetProvider> PackageInventory(LinkAssetPool pool)
    {
        Dictionary<AssetKey, LinkAssetProvider> providers = [];
        foreach (var item in pool.Providers)
            if (!providers.TryGetValue(item.Key, out var first) ||
                first.IsReferencePlaceholder && !item.IsReferencePlaceholder) providers[item.Key] = item;
        return providers;
    }

    static bool PackageMatches(AssetPackageMember? m, LinkAssetProvider p) =>
        m != null && m.Type == p.SerializedType && m.Included != p.IsReferencePlaceholder;

    byte[] PackageBytes(ZoneLinkRequest plan, bool export)
    {
        var result = new ZoneLinker().Link(plan);
        var separator = export ? "; " : Environment.NewLine;
        if (!result.Succeeded || export && result.DecodedBytes is null)
            throw new InvalidDataException((export ? "Asset package link failed: " : "") + string.Join(separator, result.Errors));
        var metadata = !export ? _revision.HeaderMetadata : Workspace.IsBlank ?
            DbHeaderAuthoringMetadata.Canonical : DbHeaderAuthoringMetadata.FromHeader(Workspace.LoadedZone.Header);
        var image = new FastFilePackager().PackageGreenfield(result.DecodedBytes!.Value,
            result.LanguageMask, result.SelectedLanguageMask, result.ImageStreamLanguageTables, headerMetadata: metadata);
        if (!image.Succeeded || export && image.Bytes is null)
            throw new InvalidDataException((export ? "Asset package container failed: " : "") +
                string.Join(separator, image.Errors.Select(x => x.Message)));
        return image.Bytes!.Value.ToArray();
    }

    public AssetPackageExportPreview PreviewAssetPackageExport(IReadOnlyList<WorkspaceAssetCatalogEntry> selections, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (selections.Count < 1) throw new ArgumentException("Select at least one asset row.", nameof(selections));
        return ExportRows(selections, null, token);
    }

    public AssetPackageExportPreview PreviewMenuPackageExport(MenuDefAsset menu, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return ExportRows([], menu, token);
    }

    AssetPackageExportPreview ExportRows(IReadOnlyList<WorkspaceAssetCatalogEntry> selections, MenuDefAsset? menu, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposedCore();
            List<AssetPackageRow> rows = [];
            try { return new(rows, CollectPackage(selections, menu, rows, token)); }
            catch (Exception e) when (e is IOException or ArgumentException or KeyNotFoundException or OverflowException
                or InvalidDataException or NotSupportedException or InvalidOperationException)
            {
                var r = selections.FirstOrDefault();
                rows.Add(new(null, menu?.SerializedAssetType ?? r?.AssetType ?? XAssetType.PhysPreset,
                    menu?.Window.Name ?? r?.OriginalName ?? r?.NormalizedName ?? "Selected rows", Status.Blocked, e.Message, []));
                return new(rows, null);
            }
        }
    }

    byte[] CollectPackage(IReadOnlyList<WorkspaceAssetCatalogEntry> selections, MenuDefAsset? menu, List<AssetPackageRow> rows,
        CancellationToken token)
    {
        var current = _revision.LinkRequest;
        var existing = PackageInventory(current.Assets);
        var target = Workspace.IsBlank ? null : Workspace.LoadedZone;
        List<AssetPackageRoot> manifest = [];
        List<LinkRoot> roots = [];
        Dictionary<AssetKey, (BaseAsset?, LoadedXZone?)> chosen = [];
        HashSet<AssetKey> explicitKeys = [];
        HashSet<LoadedXZone> zones = new(ReferenceEqualityComparer.Instance);
        Queue<(AssetKey, XAssetType, string)> pending = new();

        string Id() => $"package:selected:{roots.Count}";
        void Own(string id, AssetKey key, BaseAsset a) =>
            roots.Add(new(id, a.SerializedAssetType, LinkRootIntent.Owned, key, a.SerializedAssetName, null));

        void Include(AssetKey key, BaseAsset value, LoadedXZone? owner)
        {
            chosen.Add(key, (value, owner));
            if ((owner ?? target) is {} origin) zones.Add(origin);
            if (menu == null) Own(Id(), key, value);
            else roots.Add(new(Id(), XAssetType.Menu, LinkRootIntent.Owned, key, value.SerializedAssetName, null));
            pending.Enqueue((key, menu == null ? value.SerializedAssetType : XAssetType.Menu,
                menu == null ? "Selected asset" : "Selected Menu"));
        }

        if (menu != null)
        {
            var wire = menu.SerializedAssetName ?? throw new InvalidDataException("The selected Menu has no serialized name.");
            if (IsReferenceProvider(menu))
                throw new InvalidDataException("Load the fastfile that defines this Menu before exporting it.");
            var menuKey = AssetKey.FromDefinition(menu);
            manifest.Add(new(XAssetType.Menu, wire, LinkRootIntent.Owned));
            explicitKeys.Add(menuKey);
            Include(menuKey, menu, OwnerFor(menu, menuKey));
        }

        foreach (var row in selections)
        {
            token.ThrowIfCancellationRequested();
            if (row == null) throw new ArgumentException("Selected rows cannot contain null.", nameof(selections));
            LinkRoot? root = null;
            if (row.TargetRowIdentity is {} id)
            {
                WorkspaceAssetCatalogEntry? active = null;
                if (id.DocumentId != Document.DocumentId || !Document.TryGetRow(id, out active)
                    || !ReferenceEquals(active, row) || current.Roots.Count <= id.SerializedIndex)
                    throw new InvalidOperationException("A selected row no longer belongs to this target.");
                root = current.Roots[id.SerializedIndex];
            }
            else if (row.DependencyIdentity?.DocumentId != Document.DocumentId)
                throw new InvalidOperationException("A selected provider belongs to another target.");

            var type = root?.SerializedType ?? row.AssetType;
            var intent = root?.Intent ?? (row.IsReferencePlaceholder ? LinkRootIntent.External : LinkRootIntent.Owned);
            if (intent is LinkRootIntent.Null or LinkRootIntent.OpaqueNative)
            {
                manifest.Add(new(type, null, intent, root!.OpaqueHeader));
                roots.Add(new(Id(), type, intent, null, null, root.OpaqueHeader));
                rows.Add(new(null, type, intent.ToString(), Status.Included, "Selected structural row", []));
                continue;
            }
            var wire = root?.OriginalSerializedName ?? row.OriginalName ?? row.NormalizedName
                ?? throw new InvalidDataException("Selected asset has no wire name.");
            if (intent == LinkRootIntent.Owned) wire = wire.TrimStart(',');
            else if (intent == LinkRootIntent.External && !wire.StartsWith(',')) wire = "," + wire;
            var key = PackageKey(type, wire);
            if (!explicitKeys.Add(key)) throw new InvalidDataException($"Selected rows repeat provider {key}.");
            manifest.Add(new(type, wire, intent));
            var (asset, owner) = ResolveAssetPackageAsset(key, row, row.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition);
            if (asset != null && !IsReferenceProvider(asset)) Include(key, asset, owner);
            else
            {
                if (!ZoneLinker.SupportsExternalReference(type))
                    throw new InvalidDataException($"{type} cannot be carried as an external row.");
                roots.Add(new(Id(), type, LinkRootIntent.External, key, wire.StartsWith(',') ? wire : "," + wire, null));
                pending.Enqueue((key, type, "Selected external reference"));
            }
        }

        HashSet<AssetKey> seen = [];
        Dictionary<AssetKey, NativeStreamProviderInput> inputs = [];
        Dictionary<AssetKey, AssetPackageMember> members = [];
        HashSet<string> soundNames = new(StringComparer.OrdinalIgnoreCase);
        Queue<string> sounds = new();
        LinkAssetPool? pool = null;

        bool Reusable(AssetKey key, BaseAsset asset, LoadedXZone? owner) =>
            !ReferenceEquals(menu, asset) && asset.SerializedAssetType != XAssetType.XModelSurfs &&
            (owner != null && ReferenceEquals(owner, target) ||
             ReferenceEquals(_packageDefinitions.GetValueOrDefault(key), asset)
                && _packageDefinitionOwners.TryGetValue(key, out var zone) && ReferenceEquals(zone, owner) ||
             owner == null && _compiledAuxiliaryProviders.Values.Any(map =>
                map.TryGetValue(key, out var aux) && ReferenceEquals(aux, asset)));

        while (pending.Count > 0)
        {
            List<LinkAssetProviderSource> capture = [];
            HashSet<AssetKey> reuse = [];
            Dictionary<AssetKey, string> include = [];
            for (int left = pending.Count; left > 0; left--)
            {
                token.ThrowIfCancellationRequested();
                var (key, type, reason) = pending.Dequeue();
                if (!seen.Add(key)) continue;
                var (value, zone) = chosen.TryGetValue(key, out var pair) ? pair : ResolveAssetPackageAsset(key, null, true);
                bool full = existing.TryGetValue(key, out var prev) && !prev.IsReferencePlaceholder;
                bool allowed = zone == null || zones.Contains(zone) || full && _packageDefinitions.ContainsKey(key);
                bool owned = value != null && !IsReferenceProvider(value) && allowed;
                if (!owned)
                    (value, zone) = PhysicalDefinitions().GetValueOrDefault(key)?
                        .FirstOrDefault(x => zones.Contains(x.Owner) && IsReferenceProvider(x.Definition)) ?? default;
                if (value != null)
                {
                    var source = CreateAssetPackageSource(key, value, zone);
                    inputs.Add(key, new(key, value, zone, source));
                    if (full && owned && Reusable(key, value, zone)) reuse.Add(key);
                    else capture.Add(source);
                }
                if (owned) include[key] = reason;
                else
                {
                    members[key] = new(type, "," + key.NormalizedName, false);
                    rows.Add(new(key, type, key.NormalizedName, Status.Required, reason + "; provider remains external", []));
                }
            }

            if (capture.Count > 0) pool = pool?.WithHighestPrecedenceProviders(capture) ?? new LinkAssetPool(capture);
            var fresh = pool?.Providers.Take(capture.Count).ToArray() ?? [];
            if (reuse.Count > 0)
            {
                var kept = current.Assets.ForKeys(reuse);
                pool = pool?.WithHighestPrecedencePool(kept) ?? kept;
            }
            foreach (var p in fresh.Concat(reuse.Select(k => existing[k])))
            {
                var key = p.Key;
                if (!include.TryGetValue(key, out var reason)) continue;
                var (type, name) = (p.SerializedType, p.OriginalSerializedName);
                members.Add(key, new(type, name, true));
                rows.Add(new(key, type, name, Status.Included, reason, []));
                foreach (var d in p.CaptureDependencies(token))
                    pending.Enqueue((PackageKey(d.Type, d.Name), d.Type, $"Used by {type} '{name}'"));
                if (inputs[key].Definition is XAnimPartsAsset anim)
                    foreach (var marker in anim.Notify)
                        if (!string.IsNullOrWhiteSpace(marker.Name.Text) && soundNames.Add(marker.Name.Text))
                            sounds.Enqueue(marker.Name.Text);
            }

            if (pending.Count > 0) continue;
            while (sounds.TryDequeue(out var notify))
            {
                var suffix = "/" + notify;
                var keys = PhysicalDefinitions().Keys.Concat(_packageDefinitions.Keys)
                    .Where(k => k.Family.Type == XAssetType.Sound &&
                        k.NormalizedName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).Distinct().Take(2).ToArray();
                if (keys is [var sound] && !seen.Contains(sound))
                    pending.Enqueue((sound, XAssetType.Sound, $"Animation notify '{notify}'"));
            }
        }

        static HashSet<AssetKey> Owned(IEnumerable<LinkRoot> list) => list
            .Where(r => r.Intent == LinkRootIntent.Owned && r.Asset != null).Select(r => r.Asset!.Value).ToHashSet();
        Dictionary<LoadedXZone, HashSet<AssetKey>> topology = new(ReferenceEqualityComparer.Instance);
        var local = Owned(current.Roots);
        int closure = 0, external = 0;
        foreach (var (key, input) in inputs)
        {
            if (explicitKeys.Contains(key) || IsReferenceProvider(input.Definition)) continue;
            var registered = local;
            if (input.PhysicalOwner is {} z && !ReferenceEquals(z, target) && !topology.TryGetValue(z, out registered))
                topology[z] = registered = Owned(z.FreezeLinkRoots());
            if (registered.Contains(key)) Own($"package:closure:{closure++}", key, input.Definition);
        }
        var streams = NativeStreamPackageBuilder.Repackage([.. inputs.Values], current.LanguageMask);
        pool ??= new LinkAssetPool([]);
        if (streams.Sources.Count > 0)
        {
            var changed = streams.Sources.Select(s => PackageKey(s.Definition.SerializedAssetType,
                s.SerializedName ?? s.Definition.SerializedAssetName!)).ToArray();
            pool = pool.WithoutProviders(changed).WithHighestPrecedenceProviders(streams.Sources);
        }
        var knownKeys = pool.Providers.Select(p => p.Key)
            .Concat(roots.Where(r => r.Asset != null).Select(r => r.Asset!.Value)).ToHashSet();
        foreach (var p in pool.Providers.Where(p => !p.IsReferencePlaceholder))
        foreach (var d in p.CaptureNativeDependencies(token))
        {
            if (d.HasExternalClaim) continue;
            var key = PackageKey(d.Type, d.Name);
            if (!knownKeys.Add(key) || members.GetValueOrDefault(key)?.Included == true) continue;
            if (!ZoneLinker.SupportsExternalReference(d.Type))
                throw new InvalidDataException($"{d.Type} '{key.NormalizedName}' requires a full provider.");
            roots.Add(new($"package:external:{external++}", d.Type, LinkRootIntent.External, key, "," + key.NormalizedName, null));
        }

        // Some named dependencies survive only when registered as roots.
        HashSet<AssetKey> promoted = [];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var plan = ZoneLinker.ProjectDependencyRootOrder(new(pool, roots, current.LanguageMask,
                current.SelectedLanguageMask, current.ScriptStrings));
            var file = PackageBytes(plan, true);
            using var check = new AssetPackageZone(file, streams.ImagePackage, streams.SoundPackage);
            var found = PackageInventory(check.Request.Assets);
            foreach (var (key, p) in found)
                if (!PackageMatches(members.GetValueOrDefault(key), p))
                    throw new InvalidDataException($"Native package provider {key} differs from its inventory.");
            int before = roots.Count;
            foreach (var (key, item) in members)
            {
                if (!item.Included || found.ContainsKey(key)) continue;
                if (!promoted.Add(key))
                    throw new InvalidDataException($"Native package did not emit required provider {key}.");
                Own($"package:named:{promoted.Count}", key, inputs[key].Definition);
            }
            if (roots.Count != before) continue;
            using var zip = new MemoryStream();
            AssetPackageArchive.Write(zip, new(file, streams.ImagePackage, streams.SoundPackage, manifest, [.. members.Values]));
            return zip.ToArray();
        }
    }
}
