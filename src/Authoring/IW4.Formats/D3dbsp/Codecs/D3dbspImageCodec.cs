using IW4.Game.Codecs.GfxMap;
using IW4.Game.Codecs.Image;
using IW4.Formats.D3dbsp;
using System.Buffers.Binary;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;

namespace IW4.Formats.Codecs.D3dbsp;

internal readonly record struct D3dbspLightmapTile(
    int RuntimeLightmapIndex,
    int TileX,
    int TileY,
    int TilesWide,
    int TilesHigh,
    byte D3dbspLightmapIndex)
{
    // Native import merges source coordinates as
    // runtime = (source + tile) / atlasTileCount. Export applies this inverse.
    public float ToD3dbspU(float runtimeU) =>
        runtimeU * TilesWide - TileX;

    public float ToD3dbspV(float runtimeV) =>
        runtimeV * TilesHigh - TileY;
}

internal static class D3dbspImageCodec
{
    private const int LightmapPrimaryWidth = GfxLightmapCodec.PrimaryWidth;
    private const int LightmapPrimaryHeight = GfxLightmapCodec.PrimaryHeight;
    private const int LightmapSecondaryWidth = GfxLightmapCodec.SecondaryWidth;
    private const int LightmapSecondaryPlaneHeight = GfxLightmapCodec.SecondaryPlaneHeight;
    private const int LightmapSecondaryHeight = GfxLightmapCodec.SecondaryHeight;
    private const int LightmapPrimaryByteCount = 1024 * 1024;
    private const int LightmapSecondaryPlaneByteCount = 512 * 512 * 4;
    private const int LightmapSecondaryByteCount = 2 * LightmapSecondaryPlaneByteCount;
    private const int LightmapByteCount = LightmapPrimaryByteCount + LightmapSecondaryByteCount;

    private const int ReflectionProbeEdgeLength = GfxReflectionProbeCodec.ReflectionProbeEdgeLength;
    private const int ReflectionProbeMipCount = GfxReflectionProbeCodec.ReflectionProbeMipCount;
    private const int ReflectionProbeFaceCount = GfxReflectionProbeCodec.ReflectionProbeFaceCount;
    private const int ReflectionProbeTopMipByteCount = 64 * 64 * 4;
    private const int ReflectionProbeFacePixelByteCount = GfxReflectionProbeCodec.ReflectionProbeFacePixelByteCount;
    private const int ReflectionProbeFaceStride = GfxReflectionProbeCodec.ReflectionProbeFaceStride;
    private const int ReflectionProbeRuntimeByteCount = GfxReflectionProbeCodec.ReflectionProbeRuntimeByteCount;
    internal const int ReflectionProbeDiskPixelByteCount = 131_064;
    internal const int ReflectionProbeDiskRowByteCount = 131_140;
    private const int ReflectionProbeColorCorrectionNameByteCount = 64;

    private const uint PrimaryLightmapFormatKey = 0x01A9FF81;
    private const uint ColorImageFormatKey = 0x01AAE485;

    public static (byte[] Data, IReadOnlyList<D3dbspLightmapTile> Tiles)
        EncodeLightBytes(IReadOnlyList<GfxLightmapArray> lightmaps)
    {
        ArgumentNullException.ThrowIfNull(lightmaps);

        var layouts = new LightmapLayout[lightmaps.Count];
        int tileCount = 0;
        for (int index = 0; index < lightmaps.Count; index++)
        {
            GfxLightmapArray lightmap = lightmaps[index] ??
                throw new InvalidDataException($"GfxWorld lightmap row {index} is null.");
            GfxImageAsset primary = lightmap.Primary ??
                throw new InvalidDataException($"GfxWorld lightmap row {index} has no primary image.");
            GfxImageAsset secondary = lightmap.Secondary ??
                throw new InvalidDataException($"GfxWorld lightmap row {index} has no secondary image.");

            ValidateTwoDimensionalImage(
                primary,
                PrimaryLightmapFormatKey,
                bytesPerPixel: 1,
                $"GfxWorld lightmap row {index} primary image");
            ValidateTwoDimensionalImage(
                secondary,
                ColorImageFormatKey,
                bytesPerPixel: 4,
                $"GfxWorld lightmap row {index} secondary image");

            if (primary.Width % LightmapPrimaryWidth != 0 ||
                primary.Height % LightmapPrimaryHeight != 0)
            {
                throw new NotSupportedException(
                    $"GfxWorld lightmap row {index} primary image dimensions " +
                    $"{primary.Width}x{primary.Height} are not whole 1024x1024 d3dbsp tiles.");
            }

            int tilesWide = primary.Width / LightmapPrimaryWidth;
            int tilesHigh = primary.Height / LightmapPrimaryHeight;
            if (tilesWide == 0 || tilesHigh == 0 ||
                secondary.Width != checked(tilesWide * LightmapSecondaryWidth) ||
                secondary.Height != checked(tilesHigh * LightmapSecondaryHeight))
            {
                throw new InvalidDataException(
                    $"GfxWorld lightmap row {index} primary and secondary atlas dimensions do not share the native tile layout.");
            }

            tileCount = checked(tileCount + tilesWide * tilesHigh);
            layouts[index] = new LightmapLayout(
                primary,
                secondary,
                tilesWide,
                tilesHigh);
        }

        // Surface lightmap index 31 is the no-lightmap sentinel.
        if (tileCount > 31)
        {
            throw new NotSupportedException(
                $"The runtime lightmap atlases contain {tileCount} d3dbsp tiles; v22 supports at most 31.");
        }

        var data = new byte[checked(tileCount * LightmapByteCount)];
        var tiles = new D3dbspLightmapTile[tileCount];
        int outputIndex = 0;
        for (int lightmapIndex = 0; lightmapIndex < layouts.Length; lightmapIndex++)
        {
            LightmapLayout layout = layouts[lightmapIndex];
            byte[] primary = ToLinearPixels(
                layout.Primary,
                layout.Primary.Width,
                layout.Primary.Height,
                bytesPerPixel: 1);
            byte[] secondary = ToLinearPixels(
                layout.Secondary,
                layout.Secondary.Width,
                layout.Secondary.Height,
                bytesPerPixel: 4);
            GfxImagePixelLayout.ReverseFourBytePixelOrder(secondary);

            for (int tileY = 0; tileY < layout.TilesHigh; tileY++)
            {
                for (int tileX = 0; tileX < layout.TilesWide; tileX++)
                {
                    Span<byte> destination = data.AsSpan(
                        checked(outputIndex * LightmapByteCount),
                        LightmapByteCount);
                    CopyRectangle(
                        secondary,
                        layout.Secondary.Width,
                        sourceX: checked(tileX * LightmapSecondaryWidth),
                        sourceY: checked(tileY * LightmapSecondaryPlaneHeight),
                        LightmapSecondaryWidth,
                        LightmapSecondaryPlaneHeight,
                        bytesPerPixel: 4,
                        destination[..LightmapSecondaryPlaneByteCount]);
                    CopyRectangle(
                        secondary,
                        layout.Secondary.Width,
                        sourceX: checked(tileX * LightmapSecondaryWidth),
                        sourceY: checked((layout.TilesHigh + tileY) * LightmapSecondaryPlaneHeight),
                        LightmapSecondaryWidth,
                        LightmapSecondaryPlaneHeight,
                        bytesPerPixel: 4,
                        destination.Slice(
                            LightmapSecondaryPlaneByteCount,
                            LightmapSecondaryPlaneByteCount));
                    CopyRectangle(
                        primary,
                        layout.Primary.Width,
                        sourceX: checked(tileX * LightmapPrimaryWidth),
                        sourceY: checked(tileY * LightmapPrimaryHeight),
                        LightmapPrimaryWidth,
                        LightmapPrimaryHeight,
                        bytesPerPixel: 1,
                        destination[LightmapSecondaryByteCount..]);

                    tiles[outputIndex] = new D3dbspLightmapTile(
                        lightmapIndex,
                        tileX,
                        tileY,
                        layout.TilesWide,
                        layout.TilesHigh,
                        checked((byte)outputIndex));
                    outputIndex++;
                }
            }
        }

        return (data, Array.AsReadOnly(tiles));
    }

    public static IReadOnlyList<GfxLightmapArray> DecodeLightBytes(
        ReadOnlySpan<byte> data)
    {
        if (data.Length % LightmapByteCount != 0)
        {
            throw new InvalidDataException(
                $"The LightBytes lump length {data.Length} is not divisible by {LightmapByteCount}.");
        }

        int count = data.Length / LightmapByteCount;
        if (count > 31)
        {
            throw new InvalidDataException(
                $"The LightBytes lump contains {count} lightmaps; v22 supports at most 31.");
        }

        var lightmaps = new GfxLightmapArray[count];
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> row = data.Slice(
                checked(index * LightmapByteCount),
                LightmapByteCount);
            byte[] secondaryRgba = row[..LightmapSecondaryByteCount].ToArray();
            GfxImageChannelCodec.BgraToRgba(secondaryRgba);
            lightmaps[index] = GfxLightmapCodec.Create(index,
                row[LightmapSecondaryByteCount..], secondaryRgba);
        }

        return Array.AsReadOnly(lightmaps);
    }

    public static IReadOnlyList<(byte[] Primary, byte[] UpperRgba, byte[] LowerRgba)> DecodeRenderLightmapPlanes(ReadOnlySpan<byte> data)
    {
        if (data.Length % LightmapByteCount != 0 || data.Length / LightmapByteCount > 31)
            throw new InvalidDataException("The LightBytes lump does not contain valid v22 lightmap tiles.");

        var planes = new (byte[] Primary, byte[] UpperRgba, byte[] LowerRgba)[data.Length / LightmapByteCount];
        for (int index = 0; index < planes.Length; index++)
        {
            ReadOnlySpan<byte> row = data.Slice(index * LightmapByteCount, LightmapByteCount);
            byte[] upper = row[..LightmapSecondaryPlaneByteCount].ToArray();
            byte[] lower = row.Slice(LightmapSecondaryPlaneByteCount, LightmapSecondaryPlaneByteCount).ToArray();
            byte[] primary = row[LightmapSecondaryByteCount..].ToArray();
            GfxImageChannelCodec.BgraToRgba(upper);
            GfxImageChannelCodec.BgraToRgba(lower);
            planes[index] = (primary, upper, lower);
        }
        return Array.AsReadOnly(planes);
    }

    public static byte[] EncodeReflectionProbes(
        IReadOnlyList<GfxImageAsset?> images,
        IReadOnlyList<GfxReflectionProbe> origins)
    {
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(origins);
        if (images.Count != origins.Count)
        {
            throw new InvalidDataException(
                "GfxWorld reflection-probe image and origin tables have different counts.");
        }
        if (images.Count == 0)
        {
            throw new InvalidDataException(
                "GfxWorld reflection-probe tables do not contain the native default probe.");
        }
        if (images.Count > byte.MaxValue)
        {
            throw new NotSupportedException(
                $"GfxWorld has {images.Count} reflection probes; IW4 supports at most {byte.MaxValue} including the default probe.");
        }

        int authoredCount = images.Count - 1;
        var data = new byte[checked(authoredCount * ReflectionProbeDiskRowByteCount)];
        for (int authoredIndex = 0; authoredIndex < authoredCount; authoredIndex++)
        {
            int runtimeIndex = authoredIndex + 1;
            GfxImageAsset image = images[runtimeIndex] ??
                throw new InvalidDataException(
                    $"GfxWorld reflection-probe image row {runtimeIndex} is null.");
            ValidateReflectionProbeImage(image, runtimeIndex);
            GfxReflectionProbe origin = origins[runtimeIndex] ??
                throw new InvalidDataException(
                    $"GfxWorld reflection-probe origin row {runtimeIndex} is null.");
            Span<byte> row = data.AsSpan(
                checked(authoredIndex * ReflectionProbeDiskRowByteCount),
                ReflectionProbeDiskRowByteCount);
            WriteFiniteSingle(row, 0, origin.OffsetX, runtimeIndex);
            WriteFiniteSingle(row, 4, origin.OffsetY, runtimeIndex);
            WriteFiniteSingle(row, 8, origin.OffsetZ, runtimeIndex);
            // Runtime probe texels are already cooked. Canonical rows retain
            // those texels directly and discard the unavailable source profile.
            row.Slice(12, ReflectionProbeColorCorrectionNameByteCount).Clear();
            EncodeReflectionProbePixels(
                image,
                row[(12 + ReflectionProbeColorCorrectionNameByteCount)..]);
        }

        return data;
    }

    public static (
        IReadOnlyList<GfxImageAsset?> Images,
        IReadOnlyList<GfxReflectionProbe> Origins) DecodeReflectionProbes(
        ReadOnlySpan<byte> data)
    {
        int authoredCount = GetReflectionProbeAuthoredCount(data);

        var images = new GfxImageAsset?[authoredCount + 1];
        var origins = new GfxReflectionProbe[authoredCount + 1];
        images[0] = GfxReflectionProbeCodec.CreateDefaultImage();
        origins[0] = new GfxReflectionProbe(0, 0, 0);

        for (int authoredIndex = 0; authoredIndex < authoredCount; authoredIndex++)
        {
            int runtimeIndex = authoredIndex + 1;
            ReadOnlySpan<byte> row = data.Slice(
                checked(authoredIndex * ReflectionProbeDiskRowByteCount),
                ReflectionProbeDiskRowByteCount);
            origins[runtimeIndex] = new GfxReflectionProbe(
                ReadFiniteSingle(row, 0, runtimeIndex),
                ReadFiniteSingle(row, 4, runtimeIndex),
                ReadFiniteSingle(row, 8, runtimeIndex));
            images[runtimeIndex] = GfxReflectionProbeCodec.CreateImage(
                runtimeIndex,
                DecodeReflectionProbePixels(
                    row[(12 + ReflectionProbeColorCorrectionNameByteCount)..]));
        }

        return (Array.AsReadOnly(images), Array.AsReadOnly(origins));
    }

    public static IReadOnlyList<IReadOnlyList<byte[]>?> DecodeRenderReflectionProbeRgbaMips(
        ReadOnlySpan<byte> data)
    {
        int authoredCount = GetReflectionProbeAuthoredCount(data);
        var result = new IReadOnlyList<byte[]>?[authoredCount + 1];
        for (int authoredIndex = 0; authoredIndex < authoredCount; authoredIndex++)
        {
            ReadOnlySpan<byte> pixels = data.Slice(
                authoredIndex * ReflectionProbeDiskRowByteCount + 12 + ReflectionProbeColorCorrectionNameByteCount,
                ReflectionProbeDiskPixelByteCount);
            ReadOnlySpan<byte> origin = data.Slice(authoredIndex * ReflectionProbeDiskRowByteCount, 12);
            for (int component = 0; component < 3; component++)
                ReadFiniteSingle(origin, component * 4, authoredIndex + 1);
            var mips = new byte[ReflectionProbeMipCount][];
            for (int mip = 0; mip < ReflectionProbeMipCount; mip++)
            {
                int edge = Math.Max(1, ReflectionProbeEdgeLength >> mip);
                int faceBytes = checked(edge * edge * 4);
                var rgba = new byte[ReflectionProbeFaceCount * faceBytes];
                for (int face = 0; face < ReflectionProbeFaceCount; face++)
                {
                    Span<byte> faceRgba = rgba.AsSpan(face * faceBytes, faceBytes);
                    pixels.Slice(ReflectionProbeDiskMipOffset(face, mip), faceBytes).CopyTo(faceRgba);
                    GfxImageChannelCodec.BgraToRgba(faceRgba);
                }
                mips[mip] = rgba;
            }
            result[authoredIndex + 1] = Array.AsReadOnly(mips);
        }
        return Array.AsReadOnly(result);
    }

    private static int GetReflectionProbeAuthoredCount(ReadOnlySpan<byte> data)
    {
        if (data.Length % ReflectionProbeDiskRowByteCount != 0)
            throw new InvalidDataException(
                $"The ReflectionProbes lump length {data.Length} is not divisible by {ReflectionProbeDiskRowByteCount}.");
        int authoredCount = data.Length / ReflectionProbeDiskRowByteCount;
        if (authoredCount >= byte.MaxValue)
            throw new InvalidDataException(
                $"The ReflectionProbes lump contains {authoredCount} authored probes; IW4 supports at most {byte.MaxValue - 1} plus the default probe.");
        return authoredCount;
    }

    internal static int ReflectionProbeDiskMipOffset(int face, int mip)
    {
        if (mip == 0) return checked(face * ReflectionProbeTopMipByteCount);
        int offset = checked(ReflectionProbeFaceCount * ReflectionProbeTopMipByteCount +
            face * (ReflectionProbeFacePixelByteCount - ReflectionProbeTopMipByteCount));
        for (int earlierMip = 1; earlierMip < mip; earlierMip++)
        {
            int edge = System.Math.Max(1, ReflectionProbeEdgeLength >> earlierMip);
            offset = checked(offset + edge * edge * 4);
        }
        return offset;
    }

    private static void ValidateTwoDimensionalImage(
        GfxImageAsset image,
        uint requiredFormatKey,
        int bytesPerPixel,
        string description)
    {
        if (image.MapType != MapType.TwoDimensional ||
            image.DimensionCount != GfxImageDimension.TwoDimensional ||
            image.IsCubemap || image.Depth != 1 || image.LevelCount != 1)
        {
            throw new InvalidDataException(
                $"{description} is not a single-level two-dimensional PS3 image.");
        }
        uint formatKey = GfxImagePixelLayout.BuildFormatKey(
            image.FormatEncoding,
            image.TextureRemap);
        if (formatKey != requiredFormatKey)
        {
            throw new NotSupportedException(
                $"{description} uses format key 0x{formatKey:X8}; expected 0x{requiredFormatKey:X8}.");
        }
        int requiredBytes = checked(image.Width * image.Height * bytesPerPixel);
        ValidatePayload(image, requiredBytes, description);
        if (!image.FormatEncoding.IsLinear &&
            (!GfxImagePixelLayout.IsPowerOfTwo(image.Width) || !GfxImagePixelLayout.IsPowerOfTwo(image.Height)))
        {
            throw new NotSupportedException(
                $"{description} uses a swizzled non-power-of-two layout.");
        }
    }

    private static void ValidateReflectionProbeImage(
        GfxImageAsset image,
        int index)
    {
        string description = $"GfxWorld reflection-probe image row {index}";
        if (image.MapType != MapType.Cube ||
            image.DimensionCount != GfxImageDimension.TwoDimensional ||
            !image.IsCubemap || image.Depth != 1 ||
            image.Width != ReflectionProbeEdgeLength ||
            image.Height != ReflectionProbeEdgeLength ||
            image.LevelCount != ReflectionProbeMipCount)
        {
            throw new InvalidDataException(
                $"{description} is not the native 64x64 seven-level cubemap layout.");
        }
        uint formatKey = GfxImagePixelLayout.BuildFormatKey(
            image.FormatEncoding,
            image.TextureRemap);
        if (formatKey != ColorImageFormatKey)
        {
            throw new NotSupportedException(
                $"{description} uses format key 0x{formatKey:X8}; expected 0x{ColorImageFormatKey:X8}.");
        }
        ValidatePayload(image, ReflectionProbeRuntimeByteCount, description);
    }

    private static void ValidatePayload(
        GfxImageAsset image,
        int requiredBytes,
        string description)
    {
        if (image.PayloadBytes.Count != requiredBytes)
        {
            throw new InvalidDataException(
                $"{description} has {image.PayloadBytes.Count} payload bytes; expected {requiredBytes}.");
        }
        if (image.PayloadByteCount != image.PayloadBytes.Count)
        {
            throw new InvalidDataException(
                $"{description} declares {image.PayloadByteCount} payload bytes but materializes {image.PayloadBytes.Count}.");
        }
    }

    private static byte[] ToLinearPixels(
        GfxImageAsset image,
        int width,
        int height,
        int bytesPerPixel)
    {
        byte[] source = image.PayloadBytes as byte[] ?? image.PayloadBytes.ToArray();
        return image.FormatEncoding.IsLinear
            ? source.ToArray()
            : GfxImagePixelLayout.DeswizzleMorton(source, width, height, 1, bytesPerPixel);
    }

    private static void CopyRectangle(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceX,
        int sourceY,
        int width,
        int height,
        int bytesPerPixel,
        Span<byte> destination)
    {
        int rowByteCount = checked(width * bytesPerPixel);
        if (destination.Length != checked(rowByteCount * height))
            throw new ArgumentException("The rectangle destination has the wrong length.", nameof(destination));
        for (int row = 0; row < height; row++)
        {
            int sourceOffset = checked(
                ((sourceY + row) * sourceWidth + sourceX) * bytesPerPixel);
            source.Slice(sourceOffset, rowByteCount)
                .CopyTo(destination.Slice(checked(row * rowByteCount), rowByteCount));
        }
    }

    private static void EncodeReflectionProbePixels(
        GfxImageAsset image,
        Span<byte> destination)
    {
        if (destination.Length != ReflectionProbeDiskPixelByteCount)
            throw new ArgumentException("The reflection-probe destination has the wrong length.", nameof(destination));

        byte[] payload = image.PayloadBytes as byte[] ?? image.PayloadBytes.ToArray();
        for (int face = 0; face < ReflectionProbeFaceCount; face++)
        {
            int runtimeMipOffset = checked(face * ReflectionProbeFaceStride);
            for (int mip = 0; mip < ReflectionProbeMipCount; mip++)
            {
                int edge = System.Math.Max(1, ReflectionProbeEdgeLength >> mip);
                int mipByteCount = checked(edge * edge * 4);
                ReadOnlySpan<byte> runtimeMip = payload.AsSpan(
                    runtimeMipOffset,
                    mipByteCount);
                byte[] linear = image.FormatEncoding.IsLinear
                    ? runtimeMip.ToArray()
                    : GfxImagePixelLayout.DeswizzleMorton(runtimeMip, edge, edge, depth: 1, bytesPerPixel: 4);
                GfxImagePixelLayout.ReverseFourBytePixelOrder(linear);

                int diskOffset = ReflectionProbeDiskMipOffset(face, mip);
                linear.CopyTo(destination[diskOffset..]);
                runtimeMipOffset = checked(runtimeMipOffset + mipByteCount);
            }
        }
    }

    private static byte[] DecodeReflectionProbePixels(
        ReadOnlySpan<byte> source)
    {
        if (source.Length != ReflectionProbeDiskPixelByteCount)
            throw new ArgumentException("The reflection-probe source has the wrong length.", nameof(source));

        var payload = new byte[ReflectionProbeRuntimeByteCount];
        for (int face = 0; face < ReflectionProbeFaceCount; face++)
        {
            int runtimeMipOffset = checked(face * ReflectionProbeFaceStride);
            for (int mip = 0; mip < ReflectionProbeMipCount; mip++)
            {
                int edge = System.Math.Max(1, ReflectionProbeEdgeLength >> mip);
                int mipByteCount = checked(edge * edge * 4);
                int diskOffset = ReflectionProbeDiskMipOffset(face, mip);
                byte[] linear = source.Slice(diskOffset, mipByteCount).ToArray();
                GfxImagePixelLayout.ReverseFourBytePixelOrder(linear);
                byte[] runtimeMip = GfxImagePixelLayout.SwizzleMorton2D(
                    linear,
                    edge,
                    edge,
                    bytesPerPixel: 4);
                runtimeMip.CopyTo(payload, runtimeMipOffset);
                runtimeMipOffset = checked(runtimeMipOffset + mipByteCount);
            }
        }

        return payload;
    }

    private static float ReadFiniteSingle(
        ReadOnlySpan<byte> data,
        int offset,
        int index)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
        if (!float.IsFinite(value))
        {
            throw new InvalidDataException(
                $"Reflection probe row {index} has a non-finite origin component.");
        }
        return value;
    }

    private static void WriteFiniteSingle(
        Span<byte> data,
        int offset,
        float value,
        int index)
    {
        if (!float.IsFinite(value))
        {
            throw new InvalidDataException(
                $"Reflection probe row {index} has a non-finite origin component.");
        }
        BinaryPrimitives.WriteSingleLittleEndian(
            data[offset..],
            value == 0.0f ? 0.0f : value);
    }

    private sealed record LightmapLayout(
        GfxImageAsset Primary,
        GfxImageAsset Secondary,
        int TilesWide,
        int TilesHigh);
}
