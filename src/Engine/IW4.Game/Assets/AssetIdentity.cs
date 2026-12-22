using IW4.Game.Zone;

namespace IW4.Game.Assets
{
    public abstract class BaseAsset
    {
        // Keep the exact wire type and name, including the leading comma on a reference.
        public abstract XAssetType SerializedAssetType { get; }
        public abstract string? SerializedAssetName { get; }
        public int Offset { get; init; }
        // Load_Stream may reuse this TEMP address for the next asset.
        public XBlockAddress? StagingAddress { get; private set; }

        private XRuntimeAddress? current;
        // DB_AddXAsset replaces the initial block address with the canonical pool address.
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
