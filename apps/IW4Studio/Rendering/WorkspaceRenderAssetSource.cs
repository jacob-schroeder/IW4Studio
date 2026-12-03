using IW4.Game.Assets.Image;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Render.Assets;
using IW4.Runtime.Assets;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering;

internal static class WorkspaceRenderAssetSource
{
    internal static RenderAssetSource Create(
        FastFileWorkspace workspace,
        string consumerDescription)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerDescription);

        if (workspace.IsBlank)
        {
            // Newly authored definitions have no DB-loaded zone or memory
            // blocks. Their current material graphs are supplied as staged
            // assets by the editor.
            return new RenderAssetSource(
                BlankSourceMemory.Instance,
                new XAssetPool(),
                new Dictionary<XBlockAddress, GfxImageAsset>(),
                [],
                []);
        }

        WorkspaceZone targetZone = workspace.LoadedZones.Single(zone =>
            zone.IsTarget);
        if (!targetZone.IsActive)
        {
            throw new InvalidOperationException(
                $"The target fastfile is inactive and cannot supply {consumerDescription}.");
        }

        LoadedXZone target = targetZone.LoadResult;
        return new RenderAssetSource(
            target.Context.Blocks,
            target.Context.AssetPool,
            target.Context.GfxImagesByAddress,
            target.LoadedAssets,
            target.XAssetList.Assets);
    }

    private sealed class BlankSourceMemory : IXAssetSourceMemory
    {
        internal static readonly BlankSourceMemory Instance = new();

        private static InvalidOperationException Unavailable() => new(
            "A blank fastfile has no loaded zone memory.");

        public byte ReadByte(XBlockAddress address) => throw Unavailable();
        public int ReadInt32(XBlockAddress address) => throw Unavailable();
        public byte[] ReadBytes(XBlockAddress address, int byteCount) => throw Unavailable();
        public string ReadCString(XBlockAddress address) => throw Unavailable();
        public void WriteUInt16(XBlockAddress address, ushort value) => throw Unavailable();
        public void WriteUInt64(XBlockAddress address, ulong value) => throw Unavailable();
        public void WriteBytes(XBlockAddress address, ReadOnlySpan<byte> bytes) => throw Unavailable();
    }
}
