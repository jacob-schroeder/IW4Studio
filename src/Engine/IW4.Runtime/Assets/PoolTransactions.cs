using IW4.Game.Assets;
using IW4.Game.Zone;

namespace IW4.Runtime.Assets;

internal sealed record XAssetPoolState(XAssetSlot[] Slots, int NextSlot, uint NextOffset,
    long NextProviderId, long NextRegistrationSequence, long Revision);

public sealed partial class XAssetPool
{
    XAssetPoolTransaction? transaction;
    XAssetRuntimeAddressJournal? journal;

    // Successful batches never need lookup indexes for the saved slots.
    internal XAssetPoolState CaptureState()
    {
        var slots = new XAssetSlot[pointers.Count];
        int i = 0;
        foreach (var slot in pointers.Values) slots[i++] = slot.Clone();
        return new(slots, ordinal, cursor, nextId, sequence, Revision);
    }

    internal void RestoreState(XAssetPoolState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        names.Clear();
        pointers.Clear();
        bindings.Clear();
        vertexShaders.Clear();
        names.EnsureCapacity(state.Slots.Length);
        pointers.EnsureCapacity(state.Slots.Length);
        foreach (var slot in state.Slots)
        {
            names.Add((slot.AssetType, XAssetStableIdentity.NormalizeLookupName(slot.Name)), slot);
            IndexSlot(slot);
        }
        // A snapshot follows dictionary enumeration, which can reuse retired slots.
        bindings.Sort((left, right) => left.Address.Slot.CompareTo(right.Address.Slot));
        (ordinal, cursor, nextId, sequence, revision) = (state.NextSlot, state.NextOffset, state.NextProviderId,
            state.NextRegistrationSequence, state.Revision);
    }

    public XAssetPoolTransaction BeginTransaction() =>
        transaction = transaction == null ? new(this, CaptureState()) :
            throw new InvalidOperationException("The XAssetPool already has an active load transaction.");

    internal XAssetRuntimeAddressJournal BeginRuntimeAddressJournal() =>
        journal = journal == null ? new(this) :
            throw new InvalidOperationException("The XAssetPool already has an active runtime-address journal.");

    internal void CommitTransaction(XAssetPoolTransaction transaction) => Finish(ref this.transaction, transaction, "transaction");
    internal void CommitRuntimeAddressJournal(XAssetRuntimeAddressJournal journal) =>
        Finish(ref this.journal, journal, "runtime-address journal");

    internal void RollbackTransaction(XAssetPoolTransaction transaction, XAssetPoolState state,
        IReadOnlyDictionary<BaseAsset, XRuntimeAddress?> originalRuntimeAddresses) =>
        Finish(ref this.transaction, transaction, "transaction", originalRuntimeAddresses, state);

    internal void RollbackRuntimeAddressJournal(XAssetRuntimeAddressJournal journal,
        IReadOnlyDictionary<BaseAsset, XRuntimeAddress?> originalAddresses) =>
        Finish(ref this.journal, journal, "runtime-address journal", originalAddresses);

    void Finish<T>(ref T? active, T request, string name,
        IReadOnlyDictionary<BaseAsset, XRuntimeAddress?>? restore = null, XAssetPoolState? backup = null) where T : class
    {
        if (active != request) throw new InvalidOperationException($"XAssetPool {name} ownership is inconsistent.");
        try
        {
            if (backup != null) RestoreState(backup);
            if (restore != null)
                foreach (var pair in restore) pair.Key.RestoreRuntimeAddress(pair.Value);
        }
        finally { active = null; }
    }
}

public sealed class XAssetPoolTransaction : IDisposable
{
    readonly Dictionary<BaseAsset, XRuntimeAddress?> addresses = new(ReferenceEqualityComparer.Instance);
    (XAssetPool Pool, XAssetPoolState State)? open;
    internal XAssetPoolTransaction(XAssetPool pool, XAssetPoolState state) => open = (pool, state);
    internal void TrackRuntimeAddress(BaseAsset asset, XRuntimeAddress? originalAddress) =>
        addresses.TryAdd(asset, originalAddress);

    public void Commit() => End(true);
    public void Dispose() => End(false);
    void End(bool commit)
    {
        lock (addresses)
        {
            if (open is not {} batch) return;
            open = null;
            if (commit) batch.Pool.CommitTransaction(this);
            else batch.Pool.RollbackTransaction(this, batch.State, addresses);
        }
    }
}

// The batch journal records only the first runtime address for each mutated object.
internal sealed class XAssetRuntimeAddressJournal : IDisposable
{
    readonly Dictionary<BaseAsset, XRuntimeAddress?> entries = new(ReferenceEqualityComparer.Instance);
    XAssetPool? owner;
    internal XAssetRuntimeAddressJournal(XAssetPool pool) => owner = pool;
    internal void Track(BaseAsset asset, XRuntimeAddress? originalAddress) => entries.TryAdd(asset, originalAddress);
    internal void Commit() => Interlocked.Exchange(ref owner, null)?.CommitRuntimeAddressJournal(this);
    public void Dispose() => Interlocked.Exchange(ref owner, null)?.RollbackRuntimeAddressJournal(this, entries);
}
