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
            List<Provider>? affected = null;
            var providers = slot.Providers;
            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (provider.Owner == owner) (affected ??= []).Add(provider);
            }
            if (affected == null) continue;
            var before = slot.ActiveProvider;
            var after = slot.Choose(excluding: owner);
            var status = after is null ? XAssetSlotChangeKind.Released : before.Id == after.Id ? XAssetSlotChangeKind.Unchanged : XAssetSlotChangeKind.Promoted;
            result.Add(new(status, slot.Address, slot.AssetType, slot.Name, before, after, affected.AsReadOnly()));
        }
        // Preserve slot order for lifecycle callbacks without sorting the entire resident pool.
        result.Sort((left, right) => left.Address.Slot.CompareTo(right.Address.Slot));
        return new(owner, Revision, result.AsReadOnly());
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
            var retiring = slot.Providers.Where(provider => provider.Owner == owner).Select(provider => provider.Id);
            if (!retiring.SequenceEqual(item.RemovedProviders.Select(provider => provider.Id)))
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
        if (plan.Changes.Count > 0) ++revision;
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
