using IW4.Game.Assets.GfxMap;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Runtime.Assets.GfxMap;
using IW4.Runtime.Assets.Lifecycle;
using IW4.Runtime.Strings;

namespace IW4.Runtime.Database;

// Keep batch rollback state until deferred lifecycle and zone-memory operations finish.
public sealed class DbRuntimeBatchTransaction : IDisposable
{
    sealed record Snapshot(DbRuntime Owner, DbRuntimeState State);
    Snapshot? snapshot;

    internal DbRuntimeBatchTransaction(DbRuntime runtime, DbRuntimeState state) =>
        snapshot = new(runtime, state);

    public void Commit()
    {
        snapshot?.Owner.CommitBatch(this);
        Interlocked.Exchange(ref snapshot, null);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref snapshot, null) is { } saved)
            saved.Owner.RollbackBatch(this, saved.State);
    }
}

// Global assets and script strings are shared while each resident XZone owns independent memory.
public sealed class DbRuntime
{
    readonly List<DbLoadedXZone> resident = [], pending = [];
    long nextId = 1;
    DbLoadedXZone? staged;
    Exception? fault, aborted;
    DbRuntimeBatchTransaction? batch;
    XAssetRuntimeAddressJournal? journal;
    Finalization? deferred;

    public XAssetPool AssetPool { get; }
    public ScriptStringTable ScriptStrings { get; }
    public MaterialTechniqueStateCache MaterialTechniqueStateCache { get; }
    public IGfxImageRuntimeRegistrationHooks? GfxImageRuntimeRegistrationHooks { get; }
    public ManagedXAssetRuntimeLifecycle AssetRuntimeLifecycle { get; }
    public DbZoneMemoryAllocator ZoneMemoryAllocator { get; } = new();
    public IReadOnlyList<DbLoadedXZone> Zones { get; }
    public DbLoadedXZone? CurrentZone { get; private set; }
    public DbLoadedXZone? StagedZone => staged;
    public bool IsFaulted => fault != null;
    public Exception? PostLoadFailure => fault;
    internal bool HasActiveBatchTransaction => batch != null;

    public DbRuntime(XAssetPool? assetPool = null, ScriptStringTable? scriptStrings = null,
        MaterialTechniqueStateCache? materialTechniqueStateCache = null,
        IGfxImageRuntimeRegistrationHooks? gfxImageRuntimeRegistrationHooks = null,
        ManagedXAssetRuntimeLifecycle? assetRuntimeLifecycle = null)
    {
        AssetPool = assetPool ?? new();
        ScriptStrings = scriptStrings ?? new();
        MaterialTechniqueStateCache = materialTechniqueStateCache ?? new();
        GfxImageRuntimeRegistrationHooks = gfxImageRuntimeRegistrationHooks;
        AssetRuntimeLifecycle = assetRuntimeLifecycle ?? new();
        Zones = resident.AsReadOnly();
    }

    public void ThrowIfFaulted()
    {
        if (fault != null)
            throw new InvalidOperationException("DbRuntime cannot load or mutate another XZone after an unrecoverable runtime operation failed; pooled state or zone memory may no longer be safe to roll back.", fault);
    }

    void CheckBatch()
    {
        if (aborted != null)
            throw new InvalidOperationException("The active DB_LoadXAssets batch has failed and must be rolled back.", aborted);
    }

    internal XAssetRuntimeLifecycleTransaction? BeginZoneLifecycleTransaction()
    {
        CheckBatch();
        return HasActiveBatchTransaction ? null : AssetRuntimeLifecycle.Dispatcher.BeginTransaction();
    }

    public DbZoneHandle BeginXZoneLoad(XZone zone, IDbZoneLoadRuntimeContext context)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(context);
        ThrowIfFaulted();
        CheckBatch();
        if (!(ReferenceEquals(AssetPool, context.AssetPool) && ReferenceEquals(ScriptStrings, context.ScriptStrings) &&
              ReferenceEquals(MaterialTechniqueStateCache, context.MaterialTechniqueStateCache) &&
              ReferenceEquals(GfxImageRuntimeRegistrationHooks, context.GfxImageRuntimeRegistrationHooks) &&
              ReferenceEquals(AssetRuntimeLifecycle, context.AssetRuntimeLifecycle)))
            throw new InvalidOperationException("An XZone contribution owner can only be bound to this runtime's global asset and script-string registries.");

        DbZoneHandle id = new(nextId++);
        context.AssetLoadSession.BindZoneOwner(id);
        return id;
    }

    public void StageXZone(XZone zone, IDbZoneLoadRuntimeContext context)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(context);
        ThrowIfFaulted();
        if (staged != null)
            throw new InvalidOperationException("An XZone is already staged for DB_PostLoadXZone.");
        if (!ReferenceEquals(AssetPool, context.AssetPool))
            throw new InvalidOperationException("The staged DB load context does not use this runtime's global XAssetPool.");
        if (!ReferenceEquals(ScriptStrings, context.ScriptStrings))
            throw new InvalidOperationException("The staged DB load context does not use this runtime's global script-string table.");
        if (!ReferenceEquals(zone.Memory, context.Blocks.ZoneMemory))
            throw new InvalidOperationException("The staged XZone and DB stream state do not share the same XZoneMemory.");
        if (resident.Exists(item => ReferenceEquals(zone, item.Zone)))
            throw new InvalidOperationException($"XZone '{zone.File.Name}' is already registered.");
        var owner = context.ZoneOwner;
        if (owner.IsNone)
            throw new InvalidOperationException("The staged DbLoadContext has no XZone contribution owner.");
        staged = new(owner, zone, context, context.AssetLoadSession.FreezeZoneContributions());
    }

    // Publish the staged zone before post-load so global lookups can find it during callbacks.
    public void DB_PostLoadXZone()
    {
        var before = CurrentZone;
        var incoming = staged ?? throw new InvalidOperationException("DB_PostLoadXZone requires a staged XZone.");
        resident.Add(incoming);
        (CurrentZone, staged) = (incoming, null);
        try { RefreshBindings(); }
        catch (Exception error)
        {
            resident.RemoveAt(resident.Count - 1);
            (CurrentZone, staged, fault) = (before, null, error);
            throw;
        }
    }

    void RefreshBindings()
    {
        var entries = AssetPool.Entries;
        MaterialPostLoadProcessor.RebuildDrawSurfs(AssetPool, entries);
        foreach (var entry in entries)
            if (entry is { AssetType: XAssetType.GfxMap, Asset: GfxWorldAsset map, SourceBlocks: { } source })
                GfxWorldSurfacePostLoadProcessor.Process(map, AssetPool, source);
    }

    void RestoreZones(IEnumerable<DbLoadedXZone> zones, DbLoadedXZone? current)
    {
        resident.Clear();
        resident.AddRange(zones);
        CurrentZone = current;
    }

    void RecoverBindings()
    {
        try { RefreshBindings(); }
        catch (Exception error) { fault = error; }
    }

    public DbRuntimeBatchTransaction BeginBatchTransaction()
    {
        ThrowIfFaulted();
        if (HasActiveBatchTransaction)
            throw new InvalidOperationException("A DbRuntime batch transaction is already active.");
        if (staged != null)
            throw new InvalidOperationException("Cannot begin a DB_LoadXAssets batch while an XZone is staged.");
        if (pending.Count > 0)
            throw new InvalidOperationException("A previous DB batch still owns deferred XZone memory releases.");

        DbRuntimeState snapshot = new(AssetPool.CaptureState(), ScriptStrings.CaptureState(),
            MaterialTechniqueStateCache.CaptureState(), resident.ToArray(), CurrentZone, staged, fault, nextId);
        var effects = AssetRuntimeLifecycle.Dispatcher.BeginTransaction();
        try
        {
            journal = AssetPool.BeginRuntimeAddressJournal();
            deferred = new(effects);
            aborted = null;
            return batch = new(this, snapshot);
        }
        catch
        {
            journal?.Dispose();
            journal = null;
            effects.Dispose();
            throw;
        }
    }

    Finalization GetBatch(DbRuntimeBatchTransaction transaction)
    {
        if (batch != transaction || deferred is null)
            throw new InvalidOperationException("DbRuntime batch transaction ownership is inconsistent.");
        return deferred;
    }

    void EndBatch()
    {
        journal = null;
        deferred = null;
        aborted = null;
        batch = null;
    }

    internal void CommitBatch(DbRuntimeBatchTransaction transaction)
    {
        var releases = GetBatch(transaction);
        CheckBatch();
        try
        {
            releases.Commit(pending);
            journal?.Commit();
            pending.Clear();
            EndBatch();
        }
        catch (Exception error)
        {
            aborted = error;
            if (releases.Irreversible) fault = releases.SealFailure(error, true);
            throw;
        }
    }

    internal void RollbackBatch(DbRuntimeBatchTransaction transaction, DbRuntimeState state)
    {
        var releases = GetBatch(transaction);
        try
        {
            if (releases.Irreversible)
            {
                pending.Clear();
                journal?.Commit();
                journal = null;
                return;
            }

            var keep = state.Zones.Select(zone => zone.Handle).ToHashSet();
            var discard = resident.FindAll(zone => !keep.Contains(zone.Handle));
            AssetPool.RestoreState(state.AssetPool);
            journal?.Dispose();
            journal = null;
            ScriptStrings.RestoreState(state.ScriptStrings);
            MaterialTechniqueStateCache.RestoreState(state.MaterialTechniqueStates);
            RestoreZones(state.Zones, state.CurrentZone);
            (staged, fault, nextId) = (state.StagedZone, state.PostLoadFailure, state.NextZoneHandle);
            pending.Clear();
            try { releases.Free(discard); }
            catch (Exception error)
            {
                fault = error;
                throw;
            }
            RecoverBindings();
        }
        finally
        {
            releases.Cancel();
            journal?.Dispose();
            EndBatch();
        }
    }

    // A release callback can invalidate its allocation even when it throws.
    sealed class Finalization(XAssetRuntimeLifecycleTransaction effects)
    {
        public XAssetRuntimeLifecycleTransaction Lifecycle { get; } = effects;
        public bool Irreversible { get; private set; }
        bool committing, committed, abandoned;

        public void Check(IEnumerable<DbLoadedXZone> zones)
        {
            foreach (var item in zones)
            {
                var zone = item.Zone;
                if (!ReferenceEquals(item.Context.Blocks.ZoneMemory, zone.Memory))
                    throw new InvalidOperationException($"XZone '{zone.Name}' no longer owns its DB stream allocation.");
                if (!zone.Memory.IsReleased) continue;
                Irreversible = true;
                throw new InvalidOperationException($"XZone '{zone.Name}' memory was released before registry retirement completed.");
            }
        }

        public void Free(IEnumerable<DbLoadedXZone> zones)
        {
            Check(zones);
            foreach (var item in zones)
            {
                var zone = item.Zone;
                Irreversible = true;
                try { item.Context.Blocks.ReleaseZoneMemory(zone.Memory); }
                catch (Exception error)
                {
                    throw new InvalidOperationException($"XZone '{zone.Name}' memory release failed.", error);
                }
                if (!zone.Memory.IsReleased)
                    throw new InvalidOperationException($"XZone '{zone.Name}' memory release returned without releasing the allocation.");
            }
        }

        public void Commit(IEnumerable<DbLoadedXZone> zones)
        {
            Free(zones);
            committing = true;
            Lifecycle.Commit();
            committed = true;
        }

        public Exception SealFailure(Exception cause, bool inBatch)
        {
            abandoned = true;
            if (!committing)
            {
                try
                {
                    Lifecycle.Commit();
                    committed = true;
                    abandoned = false;
                }
                catch (Exception second)
                {
                    string reason = inBatch
                        ? "XZone memory release and batch lifecycle finalization both failed."
                        : "XZone memory release and lifecycle finalization both failed.";
                    return new AggregateException(reason, cause, second);
                }
            }
            return cause;
        }

        public void Cancel(bool local = false)
        {
            if (!abandoned && (local || !committed)) Lifecycle.Dispose();
        }
    }

    // Validate release guards and ownership before the first lifecycle effect or slot mutation.
    public DbZoneRetirementResult DB_FreeXZones(XZoneFlags freeFlags)
    {
        ThrowIfFaulted();
        CheckBatch();
        if (freeFlags is XZoneFlags.None) throw new ArgumentOutOfRangeException(nameof(freeFlags));
        if (staged != null)
            throw new InvalidOperationException("Cannot retire XZones while one is staged for DB_PostLoadXZone.");

        var removed = resident.Where(item => (item.Zone.Flags & freeFlags) != 0).Reverse().ToArray();
        if (removed.Length == 0) return new([]);
        var pool = AssetPool.CaptureState();
        var strings = ScriptStrings.CaptureState();
        var original = resident.ToArray();
        var current = CurrentZone;
        bool local = !HasActiveBatchTransaction;
        var work = local ? new Finalization(AssetRuntimeLifecycle.Dispatcher.BeginTransaction()) : deferred
            ?? throw new InvalidOperationException("XAsset retirement has no lifecycle transaction.");
        try
        {
            work.Check(removed);
            RetireProviders(removed, pool, work.Lifecycle);
            RefreshBindings();
            foreach (var item in removed)
            {
                ScriptStrings.ReleaseZoneClaims(item.Handle);
                resident.Remove(item);
            }
            CurrentZone = resident.LastOrDefault();
            if (local) work.Commit(removed);
            else pending.AddRange(removed);
            return new(Array.AsReadOnly(removed));
        }
        catch (Exception error)
        {
            if (!local) aborted = error;
            if (work.Irreversible) fault = work.SealFailure(error, !local);
            else
            {
                if (local) work.Cancel();
                AssetPool.RestoreState(pool);
                ScriptStrings.RestoreState(strings);
                RestoreZones(original, current);
                RecoverBindings();
            }
            throw;
        }
        finally
        {
            if (local) work.Cancel(local: true);
        }
    }

    void RetireProviders(DbLoadedXZone[] removed, XAssetPoolState snapshot,
        XAssetRuntimeLifecycleTransaction effects)
    {
        // Restoring installs mutable slots, so planning needs its own copy.
        var preview = new XAssetPool();
        preview.RestoreState(snapshot);
        preview.RestoreState(preview.CaptureState());

        List<XAssetProviderRetirementPlan> plans = [];
        List<XAssetSlotChange> changes = [];
        foreach (var item in removed)
        {
            var zone = item.Zone;
            if (!ReferenceEquals(zone.Memory, item.Context.Blocks.ZoneMemory) || zone.Memory.IsReleased)
                throw new InvalidOperationException($"XZone '{zone.Name}' no longer owns a live matching DB stream allocation.");
            var owned = item.Contributions;
            if (!ScriptStrings.GetZoneClaims(item.Handle).ToHashSet().SetEquals(owned.ScriptStrings))
                throw new InvalidOperationException($"XZone '{zone.Name}' script-string ownership ledger does not match the global claim table.");

            var step = preview.PlanProviderRetirement(item.Handle);
            var ids = step.Changes.SelectMany(change => change.RemovedProviders).Select(provider => provider.Id).ToHashSet();
            if (!ids.SetEquals(owned.AssetProviders))
                throw new InvalidOperationException($"XZone '{zone.Name}' asset-provider ownership ledger does not match the canonical pool.");
            XAssetRetirementPlanner.Build(step.Changes);
            preview.ApplyProviderRetirement(step);
            plans.Add(step);
            changes.AddRange(step.Changes);
        }

        var operations = XAssetRetirementPlanner.Build(changes);
        foreach (var op in operations)
            if (op.Kind == XAssetRetirementOperationKind.InvokeReleaseCallback)
                AssetRuntimeLifecycle.Dispatcher.ValidateRelease(XAssetRuntimeLifecycleContextFactory.CreateRelease(op));

        Dictionary<XAssetProviderId, XAssetReplacementDecision> replacements = [];
        foreach (var op in operations)
        {
            if (op.Kind == XAssetRetirementOperationKind.InvokeReleaseCallback)
                effects.ReleaseRuntimeState(XAssetRuntimeLifecycleContextFactory.CreateRelease(op));
            else if (op.Kind == XAssetRetirementOperationKind.RetirePoolAllocation)
                effects.RetirePoolAllocation(XAssetRuntimeLifecycleContextFactory.CreatePoolFree(op));
            else if (op.Kind == XAssetRetirementOperationKind.ReplaceActiveProvider)
            {
                var outcome = effects.ReplaceRuntimeState(XAssetRuntimeLifecycleContextFactory.CreateReplacement(op));
                if (outcome == XAssetReplacementDecision.Unresolved)
                    throw new InvalidOperationException($"Runtime state for {op.AssetType} '{op.Name}' cannot prove the mode-1 replacement result.");
                var id = op.IncomingProvider?.Id ??
                    throw new InvalidOperationException("Replacement operation has no incoming provider identity.");
                replacements.Add(id, outcome);
            }
            else throw new InvalidOperationException($"Unsupported XAsset retirement operation {op.Kind}.");
        }

        foreach (var step in plans) AssetPool.ApplyProviderRetirement(step, replacements);
        var retiring = removed.Select(zone => zone.Handle).ToHashSet();
        foreach (var slot in AssetPool.Slots)
            foreach (var provider in slot.Providers)
                if (retiring.Contains(provider.Owner))
                    throw new InvalidOperationException($"Provider {provider.Id} still references retiring zone {provider.Owner}.");
    }
}
