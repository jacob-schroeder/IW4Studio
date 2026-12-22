using IW4.Game.Zone;
using IW4.Game.Assets.Image;
using IW4.Runtime.Assets.Lifecycle.Policies;
using IW4.Runtime.Assets.Lifecycle.State;
using static System.Buffers.Binary.BinaryPrimitives;
using Key = IW4.Runtime.Assets.Lifecycle.XAssetRuntimeAllocationKey;

namespace IW4.Runtime.Assets.Lifecycle
{
    public sealed class ManagedXAssetRuntimeLifecycle : IXAssetProviderRegistrationSink
    {
        public XAssetRuntimeLifecycleDispatcher Dispatcher { get; }
        public XModelStreamRuntimeState XModelStreams { get; }
        public GfxImageRuntimeState GfxImages { get; }
        public ClipMapRuntimeState ClipMap { get; }
        public ComWorldRuntimeState ComWorld { get; }
        public GfxWorldRuntimeState GfxWorld { get; }

        public ManagedXAssetRuntimeLifecycle(XModelStreamRuntimeState? xmodelStreams = null,
            GfxImageRuntimeState? gfxImages = null, ClipMapRuntimeState? clipMap = null,
            ComWorldRuntimeState? comWorld = null, GfxWorldRuntimeState? gfxWorld = null)
        {
            List<IXAssetRuntimeLifecyclePolicy> policies =
            [
                new XModelStreamLifecyclePolicy(XModelStreams = xmodelStreams ?? new()),
                new GfxImageStreamLifecyclePolicy(GfxImages = gfxImages ?? new()),
                new ClipMapSingletonLifecyclePolicy(ClipMap = clipMap ?? new()),
                new ComWorldLifecyclePolicy(ComWorld = comWorld ?? new(default)),
                new GfxWorldGuardLifecyclePolicy(GfxWorld = gfxWorld ?? new())
            ];
            var families = XAssetTypeRuntimeMetadataCatalog.All
                .Where(metadata => metadata.HasCanonicalRegistration)
                .Select(metadata => metadata.CanonicalType);
            policies.Add(new NoRuntimeLifecyclePolicy(families.Except(policies.SelectMany(policy => policy.AssetTypes))));
            Dispatcher = new(policies);
        }

        public void RegisterProvider(XAssetPool pool, XAssetPoolAddress slotAddress, XAssetProviderId providerId)
        {
            ArgumentNullException.ThrowIfNull(pool);
            if (!pool.TryGetSlot(slotAddress, out var slot) || slot == null)
                throw new InvalidOperationException($"Cannot register runtime state for missing slot {slotAddress}.");
            var incoming = slot.Providers.SingleOrDefault(provider => provider.Id == providerId) ??
                throw new InvalidOperationException($"Cannot register runtime state for missing provider {providerId} in {slotAddress}.");

            bool head = providerId == slot.ActiveProvider.Id;
            var key = head ? Key.ForStableSlot(slotAddress) : Key.ForProvider(slotAddress, providerId.Value);
            if (slot.AssetType is XAssetType.Image or XAssetType.XModel)
            {
                if (head && slot.Providers.Where(provider => provider.Id != providerId).MinBy(provider => provider.RegistrationSequence) is {} prior)
                {
                    var displaced = Key.ForProvider(slotAddress, prior.Id.Value);
                    if (slot.AssetType == XAssetType.XModel && XModelStreams.TryGet(key, out var stream))
                        XModelStreams.Set(displaced, stream);
                    if (slot.AssetType == XAssetType.Image && GfxImages.TryGet(key, out var saved) && saved != null)
                        GfxImages.Set(displaced, saved);
                }
                if (slot.AssetType == XAssetType.XModel) XModelStreams.Set(key, default);
                else
                {
                    if (incoming.Asset is not GfxImageAsset image)
                        throw new InvalidOperationException("Image provider has an incompatible managed model.");
                    var header = new GfxImageRuntimeHeaderState(0, image.BaseWidth, image.BaseHeight,
                        image.BaseDepth, image.BaseLevelCount, image.Cached, 0);
                    GfxImages.Set(key, new GfxImageRuntimeRecord(GfxImageRuntimeSideRecord.Zero(), false, 0,
                        header, false, false, false, false, false));
                }
            }
            else if (head)
            {
                switch (slot.AssetType)
                {
                    case XAssetType.GfxMap:
                        GfxWorld.SetBspInUse(false);
                        GfxWorld.MarkTextureInitializationPending(slotAddress);
                        break;
                    case XAssetType.ColMapMp:
                        ClipMap.Replace(slot.ToActiveEntry().HeaderBytes);
                        break;
                    case XAssetType.ComMap:
                        var bytes = slot.ToActiveEntry().HeaderBytes.AsSpan();
                        if (bytes.Length < 16) throw new InvalidDataException("ComMap canonical projection is shorter than 0x10 bytes.");
                        ComWorld.Set(new ComWorldRuntimeRecord(ReadUInt32BigEndian(bytes), ReadInt32BigEndian(bytes[4..]),
                            ReadInt32BigEndian(bytes[8..]), ReadUInt32BigEndian(bytes[12..])));
                        break;
                }
            }
        }
    }
}

namespace IW4.Runtime.Assets
{
    // Image registration may update the copied incoming header before canonical provider selection.
    internal static class GfxImageRegistrationPolicy
    {
        public const string PictureFramesName = "me_pictureframes";
        public static bool IsPictureFrames(GfxImageAsset image) => image.Name == PictureFramesName;

        public static GfxImageAsset? ResolvePictureFramesRedirect(GfxImageAsset image, IGfxImageRuntimeRegistrationHooks? hooks) =>
            IsPictureFrames(image) && hooks != null && hooks.TryGetPictureFramesImage(out var redirect) ? redirect : null;

        public static bool ApplyIncomingNullPayloadHeader(GfxImageAsset image, byte[] incomingHeader,
            IGfxImageRuntimeRegistrationHooks? hooks)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(incomingHeader);
            if (incomingHeader.Length < GfxImageAsset.SerializedSize)
                throw new InvalidDataException("Incoming GfxImage header is shorter than 0x50 bytes.");
            if (image.PayloadPointer.Raw != 0 || IsPictureFrames(image)) return false;
            uint? offset = hooks != null && hooks.TryGetNullPayloadPixelsOffset(out uint pixels) ? pixels : null;
            image.ApplyNullPayloadRuntimeHeader(offset);
            incomingHeader[14] = (byte)GfxImageMemoryLocation.Main;
            if (offset is not uint value) return false;
            WriteUInt32BigEndian(incomingHeader.AsSpan(20), value);
            return true;
        }
    }
}
