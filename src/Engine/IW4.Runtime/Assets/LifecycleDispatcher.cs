using IW4.Game.Zone;
using IW4.Runtime.Assets.Lifecycle.State;
using IW4.Runtime.Assets.Lifecycle.Policies;

namespace IW4.Runtime.Assets.Lifecycle
{
    public sealed class XAssetRuntimeLifecycleDispatcher
    {
        readonly Dictionary<XAssetType, IXAssetRuntimeLifecyclePolicy> routes = [];
        readonly IXAssetRuntimeLifecyclePolicy? fallback;
        XAssetRuntimeLifecycleTransaction? open;

        public XAssetRuntimeLifecycleDispatcher(IEnumerable<IXAssetRuntimeLifecyclePolicy> policies,
            IXAssetRuntimeLifecyclePolicy? defaultPolicy = null)
        {
            ArgumentNullException.ThrowIfNull(policies);
            fallback = defaultPolicy;
            foreach (var policy in policies)
            {
                ArgumentNullException.ThrowIfNull(policy);
                foreach (var key in policy.AssetTypes)
                    if (!routes.TryAdd(key, policy))
                        throw new ArgumentException($"More than one runtime lifecycle policy handles {key}.", nameof(policies));
            }
            var all = routes.Values.AsEnumerable();
            if (fallback != null) all = all.Append(fallback);
            StateServices = Array.AsReadOnly(all.SelectMany(policy => policy.StateServices)
                .Distinct<IXAssetRuntimeStateService>(ReferenceEqualityComparer.Instance).ToArray());
        }

        public IReadOnlyCollection<IXAssetRuntimeStateService> StateServices { get; }
        IXAssetRuntimeLifecyclePolicy Find(XAssetType type) => routes.GetValueOrDefault(type) ?? fallback ??
            throw new InvalidOperationException($"No managed runtime lifecycle policy is registered for {type}.");

        public XAssetRuntimeLifecycleTransaction BeginTransaction() =>
            open = open is null ? new(this, StateServices) :
                throw new InvalidOperationException("The XAsset runtime lifecycle dispatcher already has an active transaction.");

        internal void CompleteTransaction(XAssetRuntimeLifecycleTransaction transaction) =>
            open = open == transaction ? null : throw new InvalidOperationException("Lifecycle transaction ownership is inconsistent.");

        public void ValidateRelease(XAssetReleaseContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            Find(context.AssetType).ValidateRelease(context);
        }

        internal void ReleaseRuntimeState(XAssetReleaseContext context)
        {
            var route = Find(context.AssetType);
            route.ValidateRelease(context);
            route.ReleaseRuntimeState(context);
        }

        internal XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context) =>
            Find(context.AssetType).ReplaceRuntimeState(context);

        internal void RetirePoolAllocation(XAssetPoolFreeContext context) =>
            Find(context.AssetType).RetirePoolAllocation(context);
    }

    // An uncommitted transaction restores each participating runtime service snapshot.
    public sealed class XAssetRuntimeLifecycleTransaction : IDisposable
    {
        XAssetRuntimeLifecycleDispatcher? owner;
        readonly (IXAssetRuntimeStateService service, IXAssetRuntimeStateSnapshot saved)[] undo;
        internal XAssetRuntimeLifecycleTransaction(XAssetRuntimeLifecycleDispatcher dispatcher,
            IEnumerable<IXAssetRuntimeStateService> services)
        {
            owner = dispatcher;
            undo = services.ToArray().Select(service => (service, service.CaptureSnapshot())).ToArray();
        }

        XAssetRuntimeLifecycleDispatcher Active =>
            owner ?? throw new ObjectDisposedException(nameof(XAssetRuntimeLifecycleTransaction));
        bool unresolved;
        public bool HasUnresolvedReplacement => unresolved;
        public void ReleaseRuntimeState(XAssetReleaseContext context) => Active.ReleaseRuntimeState(context);
        public void RetirePoolAllocation(XAssetPoolFreeContext context) => Active.RetirePoolAllocation(context);
        public XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context)
        {
            var result = Active.ReplaceRuntimeState(context);
            unresolved |= result == XAssetReplacementDecision.Unresolved;
            return result;
        }

        public void Commit()
        {
            var dispatch = Active;
            if (HasUnresolvedReplacement) throw new InvalidOperationException(
                "Cannot commit an XAsset lifecycle transaction with an unresolved replacement decision.");
            owner = null;
            dispatch.CompleteTransaction(this);
        }

        public void Dispose()
        {
            if (owner == null) return;
            try
            {
                for (int i = undo.Length; i > 0; )
                {
                    var (service, snapshot) = undo[--i];
                    service.RestoreSnapshot(snapshot);
                }
            }
            finally
            {
                var dispatch = owner;
                owner = null;
                dispatch.CompleteTransaction(this);
            }
        }
    }

    public abstract class XAssetRuntimeLifecyclePolicyBase : IXAssetRuntimeLifecyclePolicy
    {
        public abstract IReadOnlyCollection<XAssetType> AssetTypes { get; }
        public virtual IReadOnlyCollection<IXAssetRuntimeStateService> StateServices => [];
        public virtual void ValidateRelease(XAssetReleaseContext context) => ArgumentNullException.ThrowIfNull(context);
        public virtual void ReleaseRuntimeState(XAssetReleaseContext context) => ArgumentNullException.ThrowIfNull(context);
        public virtual void RetirePoolAllocation(XAssetPoolFreeContext context) => ArgumentNullException.ThrowIfNull(context);
        public virtual XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return XAssetReplacementDecision.CopySource;
        }

        private protected static IReadOnlyCollection<IXAssetRuntimeStateService> Service(IXAssetRuntimeStateService state) =>
            Array.AsReadOnly<IXAssetRuntimeStateService>([state ?? throw new ArgumentNullException(nameof(state))]);

        private protected static XAssetReplacementDecision Reject(XAssetReplacementContext context, XAssetType? type = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            throw new InvalidOperationException($"{type ?? context.AssetType} '{context.Name}' is a native capacity-one singleton and cannot promote a fallback provider.");
        }
    }

    public sealed class NoRuntimeLifecyclePolicy : XAssetRuntimeLifecyclePolicyBase
    {
        public override IReadOnlyCollection<XAssetType> AssetTypes { get; }
        public NoRuntimeLifecyclePolicy(IEnumerable<XAssetType> assetTypes) =>
            AssetTypes = Array.AsReadOnly((assetTypes ?? throw new ArgumentNullException(nameof(assetTypes))).Distinct().ToArray());
    }
}

namespace IW4.Runtime.Assets.Lifecycle.Policies
{
    public sealed class ClipMapSingletonLifecyclePolicy(IClipMapRuntimeState state) : XAssetRuntimeLifecyclePolicyBase
    {
        public override IReadOnlyCollection<XAssetType> AssetTypes { get; } =
            Array.AsReadOnly<XAssetType>([XAssetType.ColMapSp, XAssetType.ColMapMp]);
        public override IReadOnlyCollection<IXAssetRuntimeStateService> StateServices { get; } = Service(state);
        public override XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context) => Reject(context);
        public override void ReleaseRuntimeState(XAssetReleaseContext context)
        {
            base.ReleaseRuntimeState(context);
            state.ResetPreservingIdentity();
        }
    }

    public sealed class ComWorldLifecyclePolicy(IComWorldRuntimeState state) : XAssetRuntimeLifecyclePolicyBase
    {
        public override IReadOnlyCollection<XAssetType> AssetTypes { get; } = Array.AsReadOnly<XAssetType>([XAssetType.ComMap]);
        public override IReadOnlyCollection<IXAssetRuntimeStateService> StateServices { get; } = Service(state);
        public override XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context) => Reject(context, XAssetType.ComMap);
        public override void ReleaseRuntimeState(XAssetReleaseContext context)
        {
            base.ReleaseRuntimeState(context);
            var original = state.State;
            state.Set(original with { IsInUse = 0 });
        }
    }

    // An active BSP blocks GfxWorld release until its renderer state is detached.
    public sealed class GfxWorldGuardLifecyclePolicy(IGfxWorldRuntimeState state) : XAssetRuntimeLifecyclePolicyBase
    {
        public const string InUseMessage = "Cannot unload bsp while it is in use";
        public override IReadOnlyCollection<XAssetType> AssetTypes { get; } = Array.AsReadOnly<XAssetType>([XAssetType.GfxMap]);
        public override IReadOnlyCollection<IXAssetRuntimeStateService> StateServices { get; } = Service(state);
        public override XAssetReplacementDecision ReplaceRuntimeState(XAssetReplacementContext context) => Reject(context, XAssetType.GfxMap);
        public override void ValidateRelease(XAssetReleaseContext context)
        {
            base.ValidateRelease(context);
            if (state.IsBspInUse) throw new InvalidOperationException(InUseMessage);
        }
        public override void ReleaseRuntimeState(XAssetReleaseContext context)
        {
            base.ReleaseRuntimeState(context);
            state.ClearTextureState(context.SlotAddress);
        }
    }
}
