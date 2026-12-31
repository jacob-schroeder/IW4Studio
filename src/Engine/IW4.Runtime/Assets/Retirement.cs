using IW4.Game.Zone;
using IW4.Runtime.Assets.Lifecycle;
using IW4.Runtime.Database;
using Provider = IW4.Runtime.Assets.XAssetProviderContribution;

namespace IW4.Runtime.Assets;

// Preview zone retirement without mutating live slot topology.
public sealed record XAssetProviderRetirementPlan(DbZoneHandle Owner, long PoolRevision, IReadOnlyList<XAssetSlotChange> Changes);
public sealed record XAssetSlotChange(XAssetSlotChangeKind Kind, XAssetPoolAddress Address, XAssetType AssetType,
    string Name, Provider? PreviousActiveProvider, Provider? ActiveProvider, IReadOnlyList<Provider> RemovedProviders);
public sealed record XAssetRetirementOperation(int Sequence, XAssetRetirementOperationKind Kind, XAssetPoolAddress Address,
    XAssetType AssetType, string Name, Provider? OutgoingProvider, Provider? IncomingProvider,
    Provider? PoolAllocationProvider, XAssetRuntimeAllocationKind? AllocationKind);

public sealed partial class XAssetPool
{
    public IReadOnlyList<XAssetSlotChange> RemoveProviders(DbZoneHandle owner)
    {
        var retirement = PlanProviderRetirement(owner);
        ApplyProviderRetirement(retirement);
        return retirement.Changes;
    }

    internal void VerifyRetirement(HashSet<DbZoneHandle> retiring)
    {
        foreach (var slot in pointers.Values)
        {
            var providers = slot.Providers;
            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (retiring.Contains(provider.Owner))
                    throw new InvalidOperationException($"Provider {provider.Id} still references retiring zone {provider.Owner}.");
            }
        }
    }

    public XAssetProviderRetirementPlan PlanProviderRetirement(DbZoneHandle owner)
    {
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(owner));
        List<XAssetSlotChange> result = [];
        foreach (var slot in pointers.Values)
        {
            if (PlanSlotRetirement(slot, owner) is { } change) result.Add(change);
        }
        return OrderedPlan(owner, Revision, result);
    }

    internal IReadOnlyList<XAssetProviderRetirementPlan> PlanProviderRetirements(IReadOnlyList<DbZoneHandle> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        if (owners.Count == 1) return [PlanProviderRetirement(owners[0])];

        Dictionary<DbZoneHandle, int> ownerIndices = new(owners.Count);
        var changes = new List<XAssetSlotChange>[owners.Count];
        for (int i = 0; i < owners.Count; i++)
        {
            if (owners[i].IsNone) throw new ArgumentOutOfRangeException(nameof(owners));
            if (!ownerIndices.TryAdd(owners[i], i))
                throw new ArgumentException("Retiring zone handles must be distinct.", nameof(owners));
            changes[i] = [];
        }

        // Discover ownership from live providers independently of the zone ledgers.
        // Only slots shared by retiring zones need to simulate earlier promotions.
        List<int> affected = new(owners.Count);
        foreach (var slot in pointers.Values)
        {
            affected.Clear();
            var providers = slot.Providers;
            for (int i = 0; i < providers.Count; i++)
            {
                if (ownerIndices.TryGetValue(providers[i].Owner, out int index) && !affected.Contains(index))
                    affected.Add(index);
            }
            if (affected.Count == 0) continue;
            var preview = slot;
            if (affected.Count > 1)
            {
                affected.Sort();
                preview = slot.Clone();
            }
            for (int i = 0; i < affected.Count; i++)
            {
                int index = affected[i];
                var change = PlanSlotRetirement(preview, owners[index]) ??
                    throw new InvalidOperationException($"XAsset slot {slot.Address} lost its retiring provider while planning.");
                changes[index].Add(change);
                if (i + 1 < affected.Count) preview.RemoveProviders(owners[index]);
            }
        }

        var plans = new XAssetProviderRetirementPlan[owners.Count];
        long planRevision = Revision;
        for (int i = 0; i < owners.Count; i++)
        {
            plans[i] = OrderedPlan(owners[i], planRevision, changes[i]);
            if (changes[i].Count > 0) ++planRevision;
        }
        return plans;
    }

    static XAssetProviderRetirementPlan OrderedPlan(DbZoneHandle owner, long revision, List<XAssetSlotChange> items)
    {
        // Preserve slot order for lifecycle callbacks without sorting the entire resident pool.
        items.Sort((left, right) => left.Address.Slot.CompareTo(right.Address.Slot));
        return new(owner, revision, items.AsReadOnly());
    }

    static XAssetSlotChange? PlanSlotRetirement(XAssetSlot slot, DbZoneHandle owner)
    {
        var providers = slot.Providers;
        if (providers.Count == 1)
        {
            if (providers[0].Owner != owner) return null;
            return new(XAssetSlotChangeKind.Released, slot.Address, slot.AssetType, slot.Name,
                providers[0], null, providers);
        }

        List<Provider>? affected = null;
        for (int i = 0; i < providers.Count; i++)
        {
            var provider = providers[i];
            if (provider.Owner == owner) (affected ??= []).Add(provider);
        }
        if (affected == null) return null;
        var before = slot.ActiveProvider;
        var after = slot.Choose(excluding: owner);
        var status = after is null ? XAssetSlotChangeKind.Released : before.Id == after.Id ? XAssetSlotChangeKind.Unchanged : XAssetSlotChangeKind.Promoted;
        return new(status, slot.Address, slot.AssetType, slot.Name, before, after, affected.AsReadOnly());
    }

    static bool MatchesProviders(IReadOnlyList<Provider> providers, DbZoneHandle owner, IReadOnlyList<Provider> expected)
    {
        int matched = 0;
        for (int i = 0; i < providers.Count; i++)
        {
            var provider = providers[i];
            if (provider.Owner != owner) continue;
            if (matched >= expected.Count || provider.Id != expected[matched].Id) return false;
            matched++;
        }
        return matched == expected.Count;
    }

    public void ApplyProviderRetirement(XAssetProviderRetirementPlan plan) =>
        ApplyProviderRetirement(plan, new Dictionary<XAssetProviderId, XAssetReplacementDecision>());

    public void ApplyProviderRetirement(XAssetProviderRetirementPlan plan,
        IReadOnlyDictionary<XAssetProviderId, XAssetReplacementDecision> replacementDecisions)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(replacementDecisions);
        var owner = plan.Owner;
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(plan));
        if (Revision != plan.PoolRevision)
            throw new InvalidOperationException($"Retirement plan revision {plan.PoolRevision} is stale; canonical pool revision is {Revision}.");

        XAssetReplacementDecision Decision(XAssetSlotChange item) =>
            replacementDecisions.GetValueOrDefault(item.ActiveProvider!.Id, XAssetReplacementDecision.CopySource);

        foreach (var item in plan.Changes)
        {
            var address = item.Address;
            if (!TryGetSlot(address, out var slot) || slot!.AssetType != item.AssetType)
                throw new InvalidOperationException($"Retirement plan slot {address} no longer matches the canonical pool.");
            if (!MatchesProviders(slot.Providers, owner, item.RemovedProviders))
                throw new InvalidOperationException($"Retirement plan provider set for {address} changed before commit.");
            var survivor = slot.Choose(excluding: owner);
            if (survivor == null)
            {
                if (item.Kind != XAssetSlotChangeKind.Released)
                    throw new InvalidOperationException($"Retirement plan kind for empty slot {address} is inconsistent.");
            }
            else if (item.ActiveProvider?.Id != survivor.Id)
                throw new InvalidOperationException($"Retirement plan active provider for {address} changed before commit.");
            else if (item.Kind == XAssetSlotChangeKind.Promoted)
            {
                switch (Decision(item))
                {
                    case XAssetReplacementDecision.Unresolved:
                        throw new InvalidOperationException($"Retirement plan for {address} has an unresolved provider replacement.");
                    case XAssetReplacementDecision.KeepDestinationWithSourceName when item.AssetType != XAssetType.Image:
                        throw new InvalidOperationException($"KeepDestinationWithSourceName is not valid for {item.AssetType}.");
                }
            }
        }

        foreach (var item in plan.Changes)
        {
            var raw = item.Address.RawValue;
            var slot = pointers[raw];
            slot.RemoveProviders(owner);
            if (slot.Providers.Count == 0)
            {
                pointers.Remove(raw);
                names.Remove((slot.AssetType, XAssetStableIdentity.NormalizeLookupName(slot.Name)));
            }
            else if (item.Kind == XAssetSlotChangeKind.Promoted)
            {
                if (Decision(item) != XAssetReplacementDecision.CopySource) slot.KeepImageDestinationWithSourceName();
                else slot.CopyActiveProviderToProjection();
            }
        }
        if (plan.Changes.Count == 0) return;
        bindings.RemoveAll(slot => slot.Providers.Count == 0);
        vertexShaders.RemoveAll(slot => slot.Providers.Count == 0);
        ++revision;
    }
}

// Native mode-1 replacement keeps the semantic provider in the stable slot while retiring its old
// typed-pool allocation.
public static class XAssetRetirementPlanner
{
    public static IReadOnlyList<XAssetRetirementOperation> Build(IEnumerable<XAssetSlotChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        List<XAssetRetirementOperation> steps = [];
        foreach (var change in changes)
        {
            var type = XAssetTypeRuntimeMetadataCatalog.Get(change.AssetType);
            if (!type.HasCanonicalRegistration)
                throw new InvalidOperationException($"Native-no-op type {change.AssetType} cannot own a canonical provider retirement.");

            void Emit(XAssetRetirementOperationKind role, XAssetRuntimeAllocationKind? location,
                Provider? from = null, Provider? to = null, Provider? free = null) =>
                steps.Add(new(steps.Count, role, change.Address, change.AssetType, change.Name, from, to, free, location));

            var old = change.PreviousActiveProvider;
            if (change.Kind == XAssetSlotChangeKind.Promoted)
            {
                if (!type.AllowsFallbackPromotion)
                    throw new InvalidOperationException($"Canonical singleton type {change.AssetType} cannot promote a duplicate provider for '{change.Name}'; its runtime pool capacity is one.");
                if (old is null) throw new InvalidOperationException($"Promoted slot {change.Address} has no previous active provider.");
                var next = change.ActiveProvider ?? throw new InvalidOperationException($"Promoted slot {change.Address} has no fallback provider.");
                if (type.HasReleaseLifecycle) Emit(XAssetRetirementOperationKind.InvokeReleaseCallback, XAssetRuntimeAllocationKind.StableSlot, old);
                Emit(XAssetRetirementOperationKind.ReplaceActiveProvider, null, old, next);
                Emit(XAssetRetirementOperationKind.RetirePoolAllocation, XAssetRuntimeAllocationKind.Provider, free: next);
            }
            foreach (var removed in change.RemovedProviders)
            {
                bool wasHead = ReferenceEquals(old, removed);
                if (wasHead && change.Kind == XAssetSlotChangeKind.Promoted) continue;
                var allocation = wasHead && change.Kind == XAssetSlotChangeKind.Released ? XAssetRuntimeAllocationKind.StableSlot : XAssetRuntimeAllocationKind.Provider;
                if (type.HasReleaseLifecycle) Emit(XAssetRetirementOperationKind.InvokeReleaseCallback, allocation, removed);
                Emit(XAssetRetirementOperationKind.RetirePoolAllocation, allocation, free: removed);
            }
        }
        return steps.AsReadOnly();
    }
}
