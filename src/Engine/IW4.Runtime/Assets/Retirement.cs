using IW4.Game.Zone;
using IW4.Runtime.Assets.Lifecycle;
using IW4.Runtime.Database;
using Provider = IW4.Runtime.Assets.XAssetProviderContribution;

namespace IW4.Runtime.Assets;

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

    public XAssetProviderRetirementPlan PlanProviderRetirement(DbZoneHandle owner)
    {
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(owner));
        List<XAssetSlotChange> result = [];
        foreach (var s in Ordered)
        {
            var affected = s.Providers.Where(p => p.Owner == owner).ToArray();
            if (affected.Length == 0) continue;
            var before = s.ActiveProvider;
            var after = XAssetSlot.Choose(s.Providers.Where(p => p.Owner != owner));
            var status = after is null ? XAssetSlotChangeKind.Released : before.Id == after.Id ? XAssetSlotChangeKind.Unchanged : XAssetSlotChangeKind.Promoted;
            result.Add(new(status, s.Address, s.AssetType, s.Name, before, after, Array.AsReadOnly(affected)));
        }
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
            var retiring = slot.Providers.Where(p => p.Owner == owner).Select(p => p.Id);
            if (!retiring.SequenceEqual(item.RemovedProviders.Select(p => p.Id)))
                throw new InvalidOperationException($"Retirement plan provider set for {address} changed before commit.");
            var survivor = XAssetSlot.Choose(slot.Providers.Where(p => p.Owner != owner));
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
            var s = pointers[raw];
            s.RemoveProviders(owner);
            if (s.Providers.Count == 0)
            {
                pointers.Remove(raw);
                names.Remove((s.AssetType, XAssetStableIdentity.NormalizeLookupName(s.Name)));
            }
            else if (item.Kind == XAssetSlotChangeKind.Promoted)
            {
                if (Decision(item) != XAssetReplacementDecision.CopySource) s.KeepImageDestinationWithSourceName();
                else s.CopyActiveProviderToProjection();
            }
        }
        if (plan.Changes.Count > 0) ++revision;
    }
}

public static class XAssetRetirementPlanner
{
    public static IReadOnlyList<XAssetRetirementOperation> Build(IEnumerable<XAssetSlotChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        List<XAssetRetirementOperation> steps = [];
        foreach (var c in changes)
        {
            var type = XAssetTypeRuntimeMetadataCatalog.Get(c.AssetType);
            if (!type.HasCanonicalRegistration)
                throw new InvalidOperationException($"Native-no-op type {c.AssetType} cannot own a canonical provider retirement.");

            void Emit(XAssetRetirementOperationKind role, XAssetRuntimeAllocationKind? location,
                Provider? from = null, Provider? to = null, Provider? free = null) =>
                steps.Add(new(steps.Count, role, c.Address, c.AssetType, c.Name, from, to, free, location));

            var old = c.PreviousActiveProvider;
            if (c.Kind == XAssetSlotChangeKind.Promoted)
            {
                if (!type.AllowsFallbackPromotion)
                    throw new InvalidOperationException($"Canonical singleton type {c.AssetType} cannot promote a duplicate provider for '{c.Name}'; its runtime pool capacity is one.");
                if (old is null) throw new InvalidOperationException($"Promoted slot {c.Address} has no previous active provider.");
                var next = c.ActiveProvider ?? throw new InvalidOperationException($"Promoted slot {c.Address} has no fallback provider.");
                if (type.HasReleaseLifecycle) Emit(XAssetRetirementOperationKind.InvokeReleaseCallback, XAssetRuntimeAllocationKind.StableSlot, old);
                Emit(XAssetRetirementOperationKind.ReplaceActiveProvider, null, old, next);
                Emit(XAssetRetirementOperationKind.RetirePoolAllocation, XAssetRuntimeAllocationKind.Provider, free: next);
            }
            foreach (var removed in c.RemovedProviders)
            {
                bool wasHead = ReferenceEquals(old, removed);
                if (wasHead && c.Kind == XAssetSlotChangeKind.Promoted) continue;
                var allocation = wasHead && c.Kind == XAssetSlotChangeKind.Released ? XAssetRuntimeAllocationKind.StableSlot : XAssetRuntimeAllocationKind.Provider;
                if (type.HasReleaseLifecycle) Emit(XAssetRetirementOperationKind.InvokeReleaseCallback, allocation, removed);
                Emit(XAssetRetirementOperationKind.RetirePoolAllocation, allocation, free: removed);
            }
        }
        return steps.AsReadOnly();
    }
}
