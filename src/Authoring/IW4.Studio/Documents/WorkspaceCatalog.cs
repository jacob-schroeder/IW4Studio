using IW4.Formats.D3dbsp;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Runtime.Assets;
using IW4.Runtime.Database;
using static IW4.Studio.Documents.WorkspaceAssetOrigin;
using static IW4.Studio.Documents.WorkspaceAssetAccess;
using static IW4.Studio.Documents.WorkspaceAssetContentSource;
using Entry = IW4.Studio.Documents.WorkspaceAssetCatalogEntry;

namespace IW4.Studio.Documents;

// The link request determines root ownership even when another provider wins the runtime slot.
public sealed class WorkspaceAssetCatalog
{
    public IReadOnlyList<Entry> TargetEntries { get; }
    public IReadOnlyList<Entry> DependencyEntries { get; }
    public IReadOnlyList<Entry> Entries { get; }

    private readonly Dictionary<AssetKey, string> displaced = [];
    private readonly Dictionary<long, Entry> editable = [];

    public Entry? FindEditablePoolEntry(XAssetProviderId providerId) => editable.GetValueOrDefault(providerId.Value);
    internal string? GetWeaponOverrideSourceFile(AssetKey key) => displaced.GetValueOrDefault(key);

    internal static WorkspaceAssetCatalog Create(FastFileDocument document, IReadOnlyList<WorkspaceZone> loadedZones)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(loadedZones);
        return new(document, loadedZones);
    }

    private WorkspaceAssetCatalog(FastFileDocument document, IReadOnlyList<WorkspaceZone> zones)
    {
        var owners = zones.ToDictionary(zone => zone.LoadResult.Context.ZoneOwner,
            zone => new WorkspaceAssetProviderZone(zone.LogicalZoneName, zone.IsTarget));
        WorkspaceAssetProviderZone Owner(DbZoneHandle id) =>
            id.IsNone ? new(null) : owners.GetValueOrDefault(id) ?? new(id.ToString());

        var zone = document.IsBlank ? null : document.LoadedZone;
        IReadOnlyCollection<XAssetSlot> slots = zone is null ? [] : zone.Context.AssetPool.Slots;
        var patch = zone != null && string.Equals("patch_mp.ff", Path.GetFileName(document.SourcePath), StringComparison.OrdinalIgnoreCase);
        var later = zones.SkipWhile(zone => !zone.IsTarget).Skip(1).Where(zone => zone.IsActive)
            .ToDictionary(zone => zone.LoadResult.Context.ZoneOwner, zone => Path.GetFileName(zone.PhysicalPath));

        var roots = document.InitialLinkRequest.Roots;
        var named = roots.Where(root => root.Asset.HasValue).ToLookup(root => root.Asset!.Value);
        var targetSlots = new Dictionary<AssetKey, XAssetSlot>(named.Count);
        foreach (var slot in slots)
        {
            var key = SlotKey(slot);
            if (named.Contains(key)) targetSlots.TryAdd(key, slot);
            if (!patch || slot.AssetType != XAssetType.Weapon) continue;
            // Find the definition that would win without this patch weapon.
            var next = slot.Providers.FirstOrDefault(provider => !provider.IsReferencePlaceholder && provider.Owner != zone!.Context.ZoneOwner);
            if (next != null && later.TryGetValue(next.Owner, out var file)) displaced.Add(key, file);
        }

        (FastFileDocument, int)? Binding(XAssetSlot slot, WorkspaceAssetProviderZone owner)
        {
            var provider = slot.ActiveProvider;
            if (!owner.IsTarget || provider.IsReferencePlaceholder) return null;
            if (provider.Asset is not (PhysPresetAsset or PhysCollmapAsset or XModelSurfsAsset or TracerDefAsset or
                SndCurve or LoadedSound or MaterialShaderAsset)) return null;
            if (slot.Providers.Count(candidate => !candidate.IsReferencePlaceholder) != 1) return null;
            return document.TargetProviderIndex(provider.Id) is int index ? (document, index) : null;
        }

        Entry Describe(LinkRoot root, int index)
        {
            var id = new TargetZoneRowIdentity(document.DocumentId, index);
            var row = zone?.XAssetList.Assets[index];
            var type = root.SerializedType;
            if (root.Intent is not (LinkRootIntent.External or LinkRootIntent.Owned))
                return new(id, root.Intent == LinkRootIntent.Null ? NullRow : OpaqueRow,
                    ReadOnly, StructuralOnly, type, null, null, rawHeader: row?.RawHeader, headerKind: row?.HeaderKind);

            var wire = root.OriginalSerializedName;
            var name = root.Asset?.NormalizedName;
            var slot = root.Asset is { } key ? targetSlots.GetValueOrDefault(key) : null;
            var active = slot?.ActiveProvider;
            var owner = active == null ? null : Owner(active.Owner);
            WorkspaceAssetResolvedProvider? resolved = active is { IsReferencePlaceholder: false }
                ? new(active.Id.Value, owner!) : null;

            if (root.Intent == LinkRootIntent.External)
                return Entry.Reference(id, type, wire, name, active?.Asset, resolved, owner, row);

            var local = zone?.LoadedAssets[index].Materialization.RootProvider;
            bool shader = type is XAssetType.VertexShader or XAssetType.PixelShader;
            var edit = shader && slot != null && active != null && named[root.Asset!.Value].Count() == 1 &&
                ReferenceEquals(local?.Asset, active.Asset) ? Binding(slot, owner!) : null;
            return new(id, TargetOwnedDefinition, zone != null && shader && !edit.HasValue ? ReadOnly : Editable,
                TargetAuthoredBaseline, type, wire, name, local?.Asset, row?.RawHeader, row?.HeaderKind,
                resolved, owner, targetProvider: edit)
            {
                OverrideSourceFile = type == XAssetType.Weapon && active?.Id == local?.ProviderId &&
                    root.Asset is { } weapon ? GetWeaponOverrideSourceFile(weapon) : null
            };
        }

        TargetEntries = Array.AsReadOnly(roots.Select(Describe).ToArray());
        var dependencies = new List<Entry>(slots.Count - targetSlots.Count);
        foreach (var slot in slots)
        {
            var key = SlotKey(slot);
            if (named.Contains(key)) continue;
            var provider = slot.ActiveProvider;
            var owner = Owner(provider.Owner);
            var binding = Binding(slot, owner);
            bool missing = provider.IsReferencePlaceholder;
            dependencies.Add(new(null, DependencyOnly,
                missing ? ContentUnavailable : binding.HasValue ? Editable : ReadOnly,
                missing ? Unavailable : ResolvedProvider, slot.AssetType, slot.Name, key.NormalizedName,
                missing ? null : provider.Asset, resolvedProvider: missing ? null : new(provider.Id.Value, owner), providerZone: owner,
                dependencyIdentity: new WorkspaceDependencyAssetIdentity(document.DocumentId, provider.Id.Value),
                targetProvider: binding) { IsReferencePlaceholder = missing });
        }
        DependencyEntries = Array.AsReadOnly(dependencies.ToArray());
        Entries = Array.AsReadOnly(TargetEntries.Concat(DependencyEntries).ToArray());

        var adapters = AssetAuthoringAdapterRegistry.CreateDefault();
        var candidates = Entries.Where(entry => entry.Access == Editable && entry.ResolvedProviderZone?.IsTarget == true &&
            !entry.IsGeneratedConfigStringBaseline && !D3dbspAssetTypeFacts.IsMultiplayerType(entry.AssetType) &&
            adapters.TryGetAdapter(entry.AssetType, out _));
        foreach (var group in candidates.GroupBy(entry => entry.ResolvedProvider!.ProviderId))
        {
            if (group.Count() != 1) continue;
            var entry = group.First();
            if (entry.TargetRowIdentity is { } id &&
                zone!.LoadedAssets[id.SerializedIndex].Materialization.RootProvider?.ProviderId.Value != group.Key) continue;
            editable.Add(group.Key, entry);
        }
    }

    private static AssetKey SlotKey(XAssetSlot slot) =>
        AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(slot.AssetType), slot.Name);
}
