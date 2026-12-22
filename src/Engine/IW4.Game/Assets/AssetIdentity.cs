using IW4.Game.Zone;

namespace IW4.Game.Assets
{
    public abstract class BaseAsset
    {
        public abstract XAssetType SerializedAssetType { get; }
        public abstract string? SerializedAssetName { get; }
        public int Offset { get; init; }
        public XBlockAddress? StagingAddress { get; private set; }

        private XRuntimeAddress? current;
        public XRuntimeAddress? RuntimeAddress
        {
            get => current;
            init
            {
                current = value;
                StagingAddress = value?.BlockAddress ?? StagingAddress;
            }
        }

        // Only initial placement determines the staging address, even after a rollback.
        public void SetCanonicalRuntimeAddress(XAssetPoolAddress address) => RestoreRuntimeAddress(XRuntimeAddress.FromAssetPool(address));
        internal void RestoreRuntimeAddress(XRuntimeAddress? address) => current = address;
    }
}

namespace IW4.Game.Math
{
    public sealed class Bounds
    {
        public Vec3 MidPoint { get; set; }  public Vec3 HalfSize { get; set; }
    }
}
