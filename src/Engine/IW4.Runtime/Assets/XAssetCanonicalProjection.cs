using IW4.Game.Zone;
using System.Buffers.Binary;
using IW4.Game.Assets;
using IW4.Game.Assets.Image;
using IW4.Game.Pointers;
using IW4.Runtime.Database;

namespace IW4.Runtime.Assets;

/// <summary>
/// Copy-on-write managed projection of the native stable-head allocation.
/// Provider definitions remain zone-owned and immutable; replacement may move
/// a provider into this projection or preserve destination GfxImage state.
/// </summary>
internal sealed class XAssetCanonicalProjection
{
    private XAssetCanonicalProjection(
        BaseAsset asset,
        ReadOnlyMemory<byte> headerBytes,
        ReadOnlyMemory<byte> nativePoolCopyBytes,
        int nativePoolCopyCapturedLength,
        IXAssetSourceMemory? sourceBlocks)
    {
        Asset = asset;
        HeaderBytes = headerBytes;
        NativePoolCopyBytes = nativePoolCopyBytes;
        NativePoolCopyCapturedLength = nativePoolCopyCapturedLength;
        SourceBlocks = sourceBlocks;
    }

    public BaseAsset Asset { get; }

    public ReadOnlyMemory<byte> HeaderBytes { get; }

    public ReadOnlyMemory<byte> NativePoolCopyBytes { get; }

    public int NativePoolCopyCapturedLength { get; }

    public IXAssetSourceMemory? SourceBlocks { get; }

    public static XAssetCanonicalProjection FromProvider(
        XAssetProviderContribution provider) =>
        new(
            provider.Asset,
            provider.HeaderBytes,
            provider.NativePoolCopyBytes,
            provider.NativePoolCopyCapturedLength,
            provider.SourceBlocks);

    public XAssetCanonicalProjection WithHeaderWrite(int offset, ReadOnlySpan<byte> bytes,
        ReadOnlySpan<byte> nativeBytes)
    {
        if (offset < 0 || offset > HeaderBytes.Length - bytes.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (!nativeBytes.IsEmpty && (nativeBytes.Length != bytes.Length ||
            offset > NativePoolCopyBytes.Length - nativeBytes.Length))
            throw new ArgumentOutOfRangeException(nameof(offset));
        bool headerChanged = !HeaderBytes.Span.Slice(offset, bytes.Length).SequenceEqual(bytes);
        bool nativeChanged = !nativeBytes.IsEmpty &&
            !NativePoolCopyBytes.Span.Slice(offset, nativeBytes.Length).SequenceEqual(nativeBytes);
        if (!headerChanged && !nativeChanged) return this;

        ReadOnlyMemory<byte> header = HeaderBytes;
        ReadOnlyMemory<byte> native = NativePoolCopyBytes;
        if (headerChanged)
        {
            byte[] copy = HeaderBytes.ToArray();
            bytes.CopyTo(copy.AsSpan(offset));
            header = copy;
        }
        if (nativeChanged && HeaderBytes.Equals(NativePoolCopyBytes) && bytes.SequenceEqual(nativeBytes))
            native = header;
        else if (nativeChanged)
        {
            byte[] copy = NativePoolCopyBytes.ToArray();
            nativeBytes.CopyTo(copy.AsSpan(offset));
            native = copy;
        }
        return new(Asset, header, native, NativePoolCopyCapturedLength, SourceBlocks);
    }

    public XAssetCanonicalProjection KeepImageDestinationWithSourceName(
        XAssetProviderContribution source,
        XAssetPoolAddress slotAddress)
    {
        if (Asset is not GfxImageAsset destination ||
            source.Asset is not GfxImageAsset incoming ||
            HeaderBytes.Length < GfxImageAsset.SerializedSize ||
            source.HeaderBytes.Length < GfxImageAsset.SerializedSize)
        {
            throw new InvalidOperationException(
                "KeepDestinationWithSourceName is valid only for complete GfxImage projections.");
        }

        byte[] projectedHeader = HeaderBytes.ToArray();
        byte[] projectedPoolCopy = NativePoolCopyBytes.ToArray();
        bool resetPixels = destination.PayloadPointer.Raw != 0;
        ApplyImageReleaseHeader(projectedHeader, resetPixels);
        ApplyImageReleaseHeader(projectedPoolCopy, resetPixels);
        source.HeaderBytes.Span.Slice(0x4c, sizeof(int)).CopyTo(projectedHeader.AsSpan(0x4c, sizeof(int)));
        source.NativePoolCopyBytes.Span.Slice(0x4c, sizeof(int)).CopyTo(
            projectedPoolCopy.AsSpan(0x4c, sizeof(int)));

        GfxImageAsset projectedAsset = CreateProjectedImage(
            destination,
            incoming,
            slotAddress,
            resetPixels);
        return new XAssetCanonicalProjection(
            projectedAsset,
            projectedHeader,
            projectedPoolCopy,
            Math.Min(NativePoolCopyCapturedLength, projectedPoolCopy.Length),
            source.SourceBlocks);
    }

    private static void ApplyImageReleaseHeader(byte[] bytes, bool resetPixels)
    {
        if (!resetPixels || bytes.Length < GfxImageAsset.SerializedSize)
            return;

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x1c, sizeof(uint)), 0);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x20, sizeof(ushort)), 1);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x22, sizeof(ushort)), 1);
        bytes[0x26] = 1;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0x28, sizeof(int)), 0);
    }

    private static GfxImageAsset CreateProjectedImage(
        GfxImageAsset destination,
        GfxImageAsset incoming,
        XAssetPoolAddress slotAddress,
        bool resetPixels) =>
        new()
        {
            Offset = destination.Offset,
            RuntimeAddress = XRuntimeAddress.FromAssetPool(slotAddress),
            Format = destination.Format,
            LevelCount = destination.LevelCount,
            DimensionCount = destination.DimensionCount,
            MultiFaceControl = destination.MultiFaceControl,
            TextureControl1 = destination.TextureControl1,
            Width = destination.Width,
            Height = destination.Height,
            Depth = destination.Depth,
            MemoryLocation = destination.MemoryLocation,
            MinLodControl = destination.MinLodControl,
            RenderTargetPitch = destination.RenderTargetPitch,
            PixelsOffset = destination.PixelsOffset,
            MapType = destination.MapType,
            TextureSemantic = destination.TextureSemantic,
            Category = destination.Category,
            UseSrgbReads = destination.UseSrgbReads,
            CardMemory = resetPixels ? 0 : destination.CardMemory,
            BaseWidth = resetPixels ? (ushort)1 : destination.BaseWidth,
            BaseHeight = resetPixels ? (ushort)1 : destination.BaseHeight,
            BaseDepth = destination.BaseDepth,
            BaseLevelCount = resetPixels ? (byte)1 : destination.BaseLevelCount,
            Cached = destination.Cached,
            PayloadPointer = resetPixels
                ? XPointerReference.FromRaw(0, destination.PayloadPointer.ResolutionMode)
                : destination.PayloadPointer,
            StreamData = destination.StreamData,
            StreamImageIndex = destination.StreamImageIndex,
            StreamEntries = destination.StreamEntries,
            PayloadByteCount = resetPixels ? 0 : destination.PayloadByteCount,
            PayloadBytes = resetPixels ? [] : destination.PayloadBytes,
            NamePointer = incoming.NamePointer,
            Name = incoming.Name
        };
}
