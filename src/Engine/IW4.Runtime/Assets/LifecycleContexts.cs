using IW4.Game.Zone;
using Key = IW4.Runtime.Assets.Lifecycle.XAssetRuntimeAllocationKey;

namespace IW4.Runtime.Assets.Lifecycle;

// Typed-pool allocations have managed identities separate from zone memory ownership.
public readonly record struct XAssetRuntimeAllocationKey
{
    public XAssetRuntimeAllocationKind Kind { get; }
    public XAssetPoolAddress SlotAddress { get; }
    public long ProviderId { get; }

    XAssetRuntimeAllocationKey(XAssetPoolAddress address, long id)
    {
        (SlotAddress, ProviderId) = (address, id);
        Kind = id == 0 ? XAssetRuntimeAllocationKind.StableSlot : XAssetRuntimeAllocationKind.Provider;
    }
    public static Key ForStableSlot(XAssetPoolAddress slotAddress) => new(slotAddress, 0);
    public static Key ForProvider(XAssetPoolAddress slotAddress, long providerId) =>
        providerId > 0 ? new(slotAddress, providerId) : throw new ArgumentOutOfRangeException(nameof(providerId));
    public override string ToString() => SlotAddress + (Kind == XAssetRuntimeAllocationKind.StableSlot ?
        ":stable" : $":provider:{ProviderId}");
}

public sealed record XAssetPoolFreeContext
{
    public XAssetPoolAddress SlotAddress { get; }
    public XAssetType AssetType { get; }
    public string Name { get; }
    public Key Allocation { get; }
    public XAssetPoolFreeContext(XAssetPoolAddress slotAddress, XAssetType assetType, string name, Key allocation)
    {
        XAssetRuntimeLifecycleContextFactory.Verify(slotAddress, assetType, name, allocation, false);
        (SlotAddress, AssetType, Name, Allocation) = (slotAddress, assetType, name, allocation);
    }
}

public sealed record XAssetReleaseContext
{
    public XAssetPoolAddress SlotAddress { get; }
    public XAssetType AssetType { get; }
    public string Name { get; }
    public Key Allocation { get; }
    public XAssetReleaseContext(XAssetPoolAddress slotAddress, XAssetType assetType, string name, Key allocation)
    {
        XAssetRuntimeLifecycleContextFactory.Verify(slotAddress, assetType, name, allocation, true);
        (SlotAddress, AssetType, Name, Allocation) = (slotAddress, assetType, name, allocation);
    }
}

// Check operation roles before runtime state is mutated.
public static class XAssetRuntimeLifecycleContextFactory
{
    internal static void Verify(XAssetPoolAddress slotAddress, XAssetType assetType, string name, Key allocation, bool release)
    {
        if (assetType != slotAddress.AssetType)
            throw new ArgumentException($"Slot type {slotAddress.AssetType} does not match {(release ? "release" : "pool-free")} type {assetType}.", nameof(slotAddress));
        if (slotAddress != allocation.SlotAddress)
            throw new ArgumentException($"{(release ? "Release" : "Pool-free")} allocation does not belong to the supplied stable slot.", nameof(allocation));
        ArgumentNullException.ThrowIfNull(name);
    }

    static XAssetRetirementOperation Expect(XAssetRetirementOperation operation, XAssetRetirementOperationKind kind)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return kind == operation.Kind ? operation :
            throw new InvalidOperationException($"Expected {kind}, but operation {operation.Sequence} is {operation.Kind}.");
    }

    static void Match(XAssetRetirementOperation item, XAssetProviderContribution provider)
    {
        if (item.Sequence < 0) throw new InvalidOperationException("A retirement operation sequence cannot be negative.");
        if (item.AssetType != item.Address.AssetType) throw new InvalidOperationException("Retirement operation slot/type identity is inconsistent.");
        if (provider.AssetType != item.AssetType || !StringComparer.OrdinalIgnoreCase.Equals(provider.Name, item.Name))
            throw new InvalidOperationException($"Provider {provider.Id} identity does not match {item.AssetType} '{item.Name}'.");
    }

    static Key Allocation(XAssetRetirementOperation item, XAssetProviderContribution provider)
    {
        Match(item, provider);
        return item.AllocationKind switch
        {
            XAssetRuntimeAllocationKind.Provider => Key.ForProvider(item.Address, provider.Id.Value),
            XAssetRuntimeAllocationKind.StableSlot => Key.ForStableSlot(item.Address),
            null => throw new InvalidOperationException($"{item.Kind} requires an explicit runtime allocation kind."),
            _ => throw new InvalidOperationException($"Unsupported runtime allocation kind {item.AllocationKind}.")
        };
    }

    public static XAssetReleaseContext CreateRelease(XAssetRetirementOperation operation)
    {
        var item = Expect(operation, XAssetRetirementOperationKind.InvokeReleaseCallback);
        var retiring = item.OutgoingProvider ?? throw new InvalidOperationException("A release operation requires its exact outgoing provider.");
        if (item.PoolAllocationProvider != null || item.IncomingProvider != null)
            throw new InvalidOperationException("A release operation cannot carry replacement or pool-free provider roles.");
        return new(item.Address, item.AssetType, item.Name, Allocation(item, retiring));
    }

    public static XAssetPoolFreeContext CreatePoolFree(XAssetRetirementOperation operation)
    {
        var item = Expect(operation, XAssetRetirementOperationKind.RetirePoolAllocation);
        if (item.OutgoingProvider != null || item.IncomingProvider != null)
            throw new InvalidOperationException("A pool-free operation cannot carry outgoing/incoming replacement roles.");
        var retired = item.PoolAllocationProvider ?? throw new InvalidOperationException("A pool-free operation requires its exact allocation provider.");
        return new(item.Address, item.AssetType, item.Name, Allocation(item, retired));
    }

    public static XAssetReplacementContext CreateReplacement(XAssetRetirementOperation operation)
    {
        var item = Expect(operation, XAssetRetirementOperationKind.ReplaceActiveProvider);
        var head = item.OutgoingProvider ?? throw new InvalidOperationException("A replacement operation requires an outgoing stable-head provider.");
        var fallback = item.IncomingProvider ?? throw new InvalidOperationException("A replacement operation requires an incoming fallback provider.");
        if (item.PoolAllocationProvider != null)
            throw new InvalidOperationException("A replacement operation cannot also carry a pool-free provider role.");
        if (item.AllocationKind != null)
            throw new InvalidOperationException("Replacement source and destination allocation kinds are fixed by their roles.");
        if (head.Id == fallback.Id)
            throw new InvalidOperationException("Replacement source and destination providers must be distinct.");
        Match(item, head);
        Match(item, fallback);
        var slot = item.Address;
        return new(slot, item.AssetType, item.Name, Key.ForProvider(slot, fallback.Id.Value), Key.ForStableSlot(slot), 1);
    }
}
