using System.Buffers.Binary;
using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;
using static IW4.Game.Assets.Image.GfxImagePixelLayout;

namespace IW4.Render.Textures;

internal static class GfxImageDecoder
{
    private const int D3dFormatA8R8G8B8 = 21;
    private const int D3dFormatX8R8G8B8 = 22;
    private const int D3dFormatR5G6B5 = 23;
    private const int D3dFormatA1R5G5B5 = 25;
    private const int D3dFormatA4R4G4B4 = 26;
    private const int D3dFormatA8 = 28;
    private const int D3dFormatL8 = 50;
    private const int D3dFormatA8L8 = 51;
    private const int D3dFormatDxt1Le = 0x31545844;
    private const int D3dFormatDxt1Be = 0x44585431;
    private const int D3dFormatDxt3Le = 0x33545844;
    private const int D3dFormatDxt3Be = 0x44585433;
    private const int D3dFormatDxt5Le = 0x35545844;
    private const int D3dFormatDxt5Be = 0x44585435;
    private const uint GcmFormatKeyG8B8 = 0x01AAAB8B;
    private const uint GcmFormatKeyY16X16Float = 0x00AAFE9F;

    /// <summary>
    /// Decodes a capture-time-proven, tightly packed BC subresource without
    /// consulting an image-format declaration. This is intentionally internal:
    /// callers must first establish the authored layout proof carried by
    /// <see cref="TextureAuthoredSubresource"/>.
    /// </summary>
    internal static byte[] DecodeProvenAuthoredBc(
        AuthoredBlockCompression compression,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(payloadBytes);
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));

        return compression switch
        {
            AuthoredBlockCompression.Bc1 =>
                DecodeBc(payloadBytes, width, height, ImagePixelFormat.Bc1),
            AuthoredBlockCompression.Bc2 =>
                DecodeBc(payloadBytes, width, height, ImagePixelFormat.Bc2),
            AuthoredBlockCompression.Bc3 =>
                DecodeBc(payloadBytes, width, height, ImagePixelFormat.Bc3),
            _ => throw new ArgumentOutOfRangeException(
                nameof(compression),
                compression,
                "A proven BC format is required.")
        };
    }

    public static bool TryDecodeRgba(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        out DecodedRgbaGfxImage decoded,
        out string reason,
        bool sampleNativeChannels = false)
    {
        decoded = default;
        if (!TryValidatePayloadGeometry(image, payloadBytes, width, height, out reason))
            return false;

        if (!TryResolveDeclaredPixelFormat(
                image,
                out ImagePixelFormat pixelFormat,
                out reason))
        {
            return false;
        }

        int expectedBytes = GetTopMipSize(width, height, pixelFormat);
        if (!TryValidatePayloadLength(payloadBytes, expectedBytes, out reason))
            return false;
        if ((pixelFormat is ImagePixelFormat.Bgra32 or
                            ImagePixelFormat.Drgb32 or
                            ImagePixelFormat.Rg16Float or
                            ImagePixelFormat.G8B8 or
                            ImagePixelFormat.Luminance8) &&
            IsSwizzledGcmFormat(image.Format) &&
            (!IsPowerOfTwo(width) || !IsPowerOfTwo(height)))
        {
            string formatName = pixelFormat switch
            {
                ImagePixelFormat.Bgra32 => "CELL_GCM_TEXTURE_A8R8G8B8",
                ImagePixelFormat.Rg16Float => "CELL_GCM_TEXTURE_Y16_X16_FLOAT",
                ImagePixelFormat.G8B8 => "CELL_GCM_TEXTURE_G8B8",
                ImagePixelFormat.Luminance8 => "CELL_GCM_TEXTURE_B8",
                _ => "CELL_GCM_TEXTURE_D8R8G8B8"
            };
            reason = $"swizzled {formatName} dimensions {width}x{height} are unsupported";
            return false;
        }

        byte[] rgba;
        try
        {
            rgba = pixelFormat switch
            {
                ImagePixelFormat.Bc1 or ImagePixelFormat.Bc2 or ImagePixelFormat.Bc3 =>
                    DecodeBc(payloadBytes, width, height, pixelFormat),
                ImagePixelFormat.Rg16Float => DecodeRg16FloatPreview(
                    DecodeRg16Float(
                        payloadBytes,
                        width,
                        height,
                        depth: 1,
                        image.Format,
                        expectedBytes)),
                _ => DecodeLinear(
                    payloadBytes,
                    width,
                    height,
                    depth: 1,
                    pixelFormat,
                    image.Format,
                    expectedBytes)
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentOutOfRangeException)
        {
            reason = ex.Message;
            return false;
        }

        // Native BC decodes expose the same RGBA channels as the GPU upload.
        // Other formats can use preview-specific expansion or quantization.
        if (sampleNativeChannels && IsGcmFormat(image.Format) &&
            image.FormatEncoding.BaseFormat is GfxImageBaseFormat.CompressedDxt1 or
                GfxImageBaseFormat.CompressedDxt23 or GfxImageBaseFormat.CompressedDxt45)
        {
            RsxTextureSwizzleDecoder.Decode(RsxTextureCommandBuilder.FromImage(image))
                .ApplyToRgba(rgba);
        }

        decoded = new DecodedRgbaGfxImage(
            image.Name ?? "unnamed_image",
            width,
            height,
            DescribeFormat(image.Format),
            HasTransparency(rgba),
            rgba);
        return true;
    }

    public static bool TryDecodeTexture(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        out DecodedTextureImage decoded,
        out string reason)
    {
        decoded = default;
        if (!TryResolveDeclaredPixelFormat(
                image,
                out ImagePixelFormat pixelFormat,
                out reason))
        {
            return false;
        }
        if (pixelFormat != ImagePixelFormat.Rg16Float)
        {
            if (!TryDecodeRgba(
                    image,
                    payloadBytes,
                    width,
                    height,
                    out DecodedRgbaGfxImage rgba,
                    out reason))
            {
                return false;
            }

            decoded = new DecodedTextureImage(
                rgba.Name,
                rgba.Width,
                rgba.Height,
                rgba.Format,
                DecodedTexturePixelFormat.Rgba8Unorm,
                rgba.HasTransparency,
                rgba.RgbaBytes);
            return true;
        }

        if (!TryValidatePayloadGeometry(image, payloadBytes, width, height, out reason))
            return false;

        int expectedBytes = GetTopMipSize(width, height, pixelFormat);
        if (!TryValidatePayloadLength(payloadBytes, expectedBytes, out reason))
            return false;
        if (IsSwizzledGcmFormat(image.Format) &&
            (!IsPowerOfTwo(width) || !IsPowerOfTwo(height)))
        {
            reason = $"swizzled CELL_GCM_TEXTURE_Y16_X16_FLOAT dimensions {width}x{height} are unsupported";
            return false;
        }

        try
        {
            decoded = new DecodedTextureImage(
                image.Name ?? "unnamed_image",
                width,
                height,
                DescribeFormat(image.Format),
                DecodedTexturePixelFormat.Rg16Float,
                HasTransparency: false,
                DecodeRg16Float(
                    payloadBytes,
                    width,
                    height,
                    depth: 1,
                    image.Format,
                    expectedBytes));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or
                                   NotSupportedException or
                                   ArgumentOutOfRangeException)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool TryValidatePayloadGeometry(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        out string reason)
    {
        reason = string.Empty;
        if (payloadBytes.Count == 0)
        {
            reason = "no payload bytes";
            return false;
        }
        if (width <= 0 || height <= 0)
        {
            reason = $"invalid dimensions {width}x{height}";
            return false;
        }
        if (image.Depth > 1)
        {
            reason = $"3D/depth textures are not decoded yet (depth={image.Depth})";
            return false;
        }

        return true;
    }

    private static bool TryValidatePayloadLength(
        IReadOnlyList<byte> payloadBytes,
        int expectedBytes,
        out string reason)
    {
        reason = string.Empty;
        if (payloadBytes.Count >= expectedBytes)
            return true;

        reason = $"payload has 0x{payloadBytes.Count:X} byte(s), needs 0x{expectedBytes:X}";
        return false;
    }

    public static bool TryDecodeCubeRgba(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        out DecodedRgbaGfxCube decoded,
        out string reason) =>
        TryDecodeCubeRgba(
            image,
            payloadBytes,
            image.Width,
            image.Height,
            Math.Max(1, (int)image.LevelCount),
            out decoded,
            out reason);

    public static bool TryDecodeCubeRgba(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int mipCount,
        out DecodedRgbaGfxCube decoded,
        out string reason)
    {
        decoded = default;
        reason = string.Empty;
        if (image.MapType != MapType.Cube || !image.IsCubemap)
        {
            reason = $"image is not an RSX cubemap (mapType=0x{(byte)image.MapType:X2}, multiFace=0x{image.MultiFaceControl:X2})";
            return false;
        }
        if (image.Depth != 1 || width != height || !IsPowerOfTwo(width))
        {
            reason = $"unsupported cubemap dimensions {width}x{height}x{image.Depth}";
            return false;
        }
        if (mipCount <= 0 || mipCount > 16)
        {
            reason = $"unsupported cubemap mip count {mipCount}";
            return false;
        }

        ImagePixelFormat pixelFormat = ResolvePixelFormat(image.Format);
        if (pixelFormat is not (ImagePixelFormat.Bgra32 or
                                ImagePixelFormat.Bc1 or
                                ImagePixelFormat.Bc2 or
                                ImagePixelFormat.Bc3))
        {
            reason = $"cubemap format 0x{image.Format:X2} is not decoded yet";
            return false;
        }

        var mipSizes = new int[mipCount];
        int faceDataSize = 0;
        for (int mipLevel = 0; mipLevel < mipCount; mipLevel++)
        {
            int mipWidth = Math.Max(1, width >> mipLevel);
            int mipHeight = Math.Max(1, height >> mipLevel);
            mipSizes[mipLevel] = GetTopMipSize(mipWidth, mipHeight, pixelFormat);
            faceDataSize = checked(faceDataSize + mipSizes[mipLevel]);
        }

        int faceStride = Align(faceDataSize, 128);
        int requiredBytes = checked(faceStride * 6);
        if (payloadBytes.Count != requiredBytes)
        {
            reason = $"cubemap payload has 0x{payloadBytes.Count:X} bytes, exact RSX layer/mip layout needs 0x{requiredBytes:X}";
            return false;
        }

        byte[] payload = payloadBytes as byte[] ?? payloadBytes.ToArray();
        var faces = new List<IReadOnlyList<DecodedRgbaGfxImage>>(6);
        for (int face = 0; face < 6; face++)
        {
            int faceOffset = face * faceStride;
            int mipOffset = 0;
            var decodedMips = new List<DecodedRgbaGfxImage>(mipCount);
            for (int mipLevel = 0; mipLevel < mipCount; mipLevel++)
            {
                int mipWidth = Math.Max(1, width >> mipLevel);
                int mipHeight = Math.Max(1, height >> mipLevel);
                int mipSize = mipSizes[mipLevel];
                byte[] rawMip = payload.AsSpan(faceOffset + mipOffset, mipSize).ToArray();
                if (!TryDecodeRgba(image, rawMip, mipWidth, mipHeight, out DecodedRgbaGfxImage rgba, out reason))
                    return false;
                decodedMips.Add(rgba);
                mipOffset += mipSize;
            }
            faces.Add(decodedMips);
        }

        decoded = new DecodedRgbaGfxCube(faces);
        return true;
    }

    internal static bool TryDecodeVolumeRgba(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int depth,
        out byte[] rgbaBytes,
        out string reason)
    {
        rgbaBytes = [];
        reason = string.Empty;
        if (image.MapType != MapType.ThreeDimensional ||
            image.DimensionCount != GfxImageDimension.ThreeDimensional ||
            image.IsCubemap)
        {
            reason =
                $"image is not an RSX volume texture (mapType=0x{(byte)image.MapType:X2}, " +
                $"dimension={image.DimensionCount}, multiFace=0x{image.MultiFaceControl:X2})";
            return false;
        }
        if (payloadBytes.Count == 0)
        {
            reason = "no payload bytes";
            return false;
        }
        if (width <= 0 || height <= 0 || depth <= 0)
        {
            reason = $"invalid volume dimensions {width}x{height}x{depth}";
            return false;
        }
        if (!TryResolveDeclaredPixelFormat(
                image,
                out ImagePixelFormat pixelFormat,
                out reason))
        {
            return false;
        }

        int expectedBytes;
        try
        {
            expectedBytes = checked(
                GetTopMipSize(width, height, pixelFormat) * depth);
        }
        catch (OverflowException)
        {
            reason = $"volume dimensions {width}x{height}x{depth} are too large";
            return false;
        }
        if (payloadBytes.Count < expectedBytes)
        {
            reason =
                $"payload has 0x{payloadBytes.Count:X} byte(s), needs 0x{expectedBytes:X}";
            return false;
        }

        bool requiresMortonDeswizzle =
            (pixelFormat is ImagePixelFormat.Bgra32 or
                            ImagePixelFormat.Drgb32 or
                            ImagePixelFormat.Rg16Float or
                            ImagePixelFormat.G8B8 or
                            ImagePixelFormat.Luminance8) &&
            IsSwizzledGcmFormat(image.Format);
        if (requiresMortonDeswizzle &&
            (!IsPowerOfTwo(width) ||
             !IsPowerOfTwo(height) ||
             !IsPowerOfTwo(depth)))
        {
            reason =
                $"swizzled volume dimensions {width}x{height}x{depth} are unsupported";
            return false;
        }

        try
        {
            rgbaBytes = pixelFormat switch
            {
                ImagePixelFormat.Bc1 or ImagePixelFormat.Bc2 or ImagePixelFormat.Bc3 => DecodeBcVolume(
                    payloadBytes,
                    width,
                    height,
                    depth,
                    pixelFormat),
                ImagePixelFormat.Rg16Float => DecodeRg16FloatPreview(
                    DecodeRg16Float(
                        payloadBytes,
                        width,
                        height,
                        depth,
                        image.Format,
                        expectedBytes)),
                _ => DecodeLinear(
                    payloadBytes,
                    width,
                    height,
                    depth,
                    pixelFormat,
                    image.Format,
                    expectedBytes)
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or
                                   NotSupportedException or
                                   ArgumentOutOfRangeException or
                                   OverflowException)
        {
            reason = ex.Message;
            return false;
        }

        return true;
    }

    private static byte[] DecodeBcVolume(
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int depth,
        ImagePixelFormat pixelFormat)
    {
        int bytesPerSlice = GetTopMipSize(width, height, pixelFormat);
        int blockByteCount = pixelFormat == ImagePixelFormat.Bc1 ? 8 : 16;
        byte[] source = payloadBytes as byte[] ?? payloadBytes.ToArray();
        if (depth > 1 &&
            IsPowerOfTwo(width) &&
            IsPowerOfTwo(height))
        {
            source = UntileBcVolumeVtc(
                source,
                width,
                height,
                depth,
                blockByteCount);
        }

        byte[] result = new byte[checked(width * height * depth * 4)];
        int decodedSliceBytes = checked(width * height * 4);
        for (int slice = 0; slice < depth; slice++)
        {
            byte[] decoded = DecodeBcMip(
                source.AsSpan(slice * bytesPerSlice, bytesPerSlice),
                width,
                height,
                pixelFormat);
            decoded.CopyTo(result, slice * decodedSliceBytes);
        }
        return result;
    }

    private static byte[] UntileBcVolumeVtc(
        byte[] source,
        int width,
        int height,
        int depth,
        int blockByteCount)
    {
        int widthInBlocks = Math.Max(1, (width + 3) / 4);
        int heightInBlocks = Math.Max(1, (height + 3) / 4);
        int blocksPerSlice = checked(widthInBlocks * heightInBlocks);
        byte[] result = new byte[checked(
            blocksPerSlice * depth * blockByteCount)];
        int destinationBlockOffset = 0;
        int sourceBlockOffset = 0;
        int tiledDepth = depth / 4 * 4;

        for (int slice = 0; slice < tiledDepth; slice++)
        {
            for (int block = 0; block < blocksPerSlice; block++)
            {
                CopyBlock(
                    source,
                    sourceBlockOffset + block * 4,
                    result,
                    destinationBlockOffset + block,
                    blockByteCount);
            }

            destinationBlockOffset += blocksPerSlice;
            sourceBlockOffset = (slice & 3) == 3
                ? checked(sourceBlockOffset + blocksPerSlice * 4 - 3)
                : checked(sourceBlockOffset + 1);
        }

        int tailDepth = depth - tiledDepth;
        for (int slice = 0; slice < tailDepth; slice++)
        {
            for (int block = 0; block < blocksPerSlice; block++)
            {
                CopyBlock(
                    source,
                    sourceBlockOffset + block * tailDepth,
                    result,
                    destinationBlockOffset + block,
                    blockByteCount);
            }

            destinationBlockOffset += blocksPerSlice;
            sourceBlockOffset++;
        }

        return result;
    }

    private static void CopyBlock(
        byte[] source,
        int sourceBlock,
        byte[] destination,
        int destinationBlock,
        int blockByteCount)
    {
        source.AsSpan(sourceBlock * blockByteCount, blockByteCount)
            .CopyTo(destination.AsSpan(
                destinationBlock * blockByteCount,
                blockByteCount));
    }

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    private static bool HasTransparency(byte[] rgba)
    {
        for (int index = 3; index < rgba.Length; index += 4)
        {
            if (rgba[index] < 255)
                return true;
        }

        return false;
    }

    private static int GetTopMipSize(int width, int height, ImagePixelFormat format)
    {
        return format switch
        {
            ImagePixelFormat.Bc1 => checked(Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 8),
            ImagePixelFormat.Bc2 or ImagePixelFormat.Bc3 => checked(Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 16),
            ImagePixelFormat.Bgra32 or ImagePixelFormat.Bgrx32 or ImagePixelFormat.Drgb32 or ImagePixelFormat.Rg16Float => checked(width * height * 4),
            ImagePixelFormat.G8B8 or ImagePixelFormat.Rgb565 or ImagePixelFormat.A1Rgb555 or ImagePixelFormat.Argb4444 or ImagePixelFormat.AlphaLuminance8 => checked(width * height * 2),
            ImagePixelFormat.Alpha8 or ImagePixelFormat.Luminance8 => checked(width * height),
            _ => 0
        };
    }

    private static ImagePixelFormat ResolvePixelFormat(int format)
    {
        return StripGcmFlags(format) switch
        {
            D3dFormatA8R8G8B8 or
            (int)GfxImageBaseFormat.A8R8G8B8 => ImagePixelFormat.Bgra32,
            (int)GfxImageBaseFormat.Y16X16Float =>
                ImagePixelFormat.Rg16Float,
            (int)GfxImageBaseFormat.D8R8G8B8 =>
                ImagePixelFormat.Drgb32,
            (int)GfxImageBaseFormat.G8B8 => ImagePixelFormat.G8B8,
            D3dFormatX8R8G8B8 => ImagePixelFormat.Bgrx32,
            D3dFormatR5G6B5 => ImagePixelFormat.Rgb565,
            D3dFormatA1R5G5B5 => ImagePixelFormat.A1Rgb555,
            D3dFormatA4R4G4B4 => ImagePixelFormat.Argb4444,
            D3dFormatA8 => ImagePixelFormat.Alpha8,
            D3dFormatL8 or (int)GfxImageBaseFormat.B8 =>
                ImagePixelFormat.Luminance8,
            D3dFormatA8L8 => ImagePixelFormat.AlphaLuminance8,
            D3dFormatDxt1Le or D3dFormatDxt1Be or
            (int)GfxImageBaseFormat.CompressedDxt1 => ImagePixelFormat.Bc1,
            D3dFormatDxt3Le or D3dFormatDxt3Be or
            (int)GfxImageBaseFormat.CompressedDxt23 => ImagePixelFormat.Bc2,
            D3dFormatDxt5Le or D3dFormatDxt5Be or
            (int)GfxImageBaseFormat.CompressedDxt45 => ImagePixelFormat.Bc3,
            _ => ImagePixelFormat.Unknown
        };
    }

    private static bool TryResolveDeclaredPixelFormat(
        GfxImageAsset image,
        out ImagePixelFormat pixelFormat,
        out string reason)
    {
        pixelFormat = ResolvePixelFormat(image.Format);
        if (pixelFormat == ImagePixelFormat.Unknown)
        {
            reason = $"unsupported format 0x{image.Format:X2}";
            return false;
        }

        uint formatKey = BuildFormatKey(
            image.FormatEncoding,
            image.TextureRemap);
        if (pixelFormat == ImagePixelFormat.G8B8 &&
            formatKey != GcmFormatKeyG8B8)
        {
            reason =
                $"unsupported CELL_GCM_TEXTURE_G8B8 native format key 0x{formatKey:X8}";
            return false;
        }
        if (pixelFormat == ImagePixelFormat.Rg16Float &&
            formatKey != GcmFormatKeyY16X16Float)
        {
            reason =
                $"unsupported CELL_GCM_TEXTURE_Y16_X16_FLOAT native format key 0x{formatKey:X8}";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    internal static string DescribeFormat(int format)
    {
        return StripGcmFlags(format) switch
        {
            D3dFormatA8R8G8B8 => $"D3DFMT_A8R8G8B8 (0x{format:X2})",
            D3dFormatX8R8G8B8 => $"D3DFMT_X8R8G8B8 (0x{format:X2})",
            D3dFormatR5G6B5 => $"D3DFMT_R5G6B5 (0x{format:X2})",
            D3dFormatA1R5G5B5 => $"D3DFMT_A1R5G5B5 (0x{format:X2})",
            D3dFormatA4R4G4B4 => $"D3DFMT_A4R4G4B4 (0x{format:X2})",
            D3dFormatA8 => $"D3DFMT_A8 (0x{format:X2})",
            D3dFormatL8 => $"D3DFMT_L8 (0x{format:X2})",
            D3dFormatA8L8 => $"D3DFMT_A8L8 (0x{format:X2})",
            D3dFormatDxt1Le or D3dFormatDxt1Be => $"D3DFMT_DXT1 (0x{format:X8})",
            D3dFormatDxt3Le or D3dFormatDxt3Be => $"D3DFMT_DXT3 (0x{format:X8})",
            D3dFormatDxt5Le or D3dFormatDxt5Be => $"D3DFMT_DXT5 (0x{format:X8})",
            (int)GfxImageBaseFormat.A8R8G8B8 =>
                $"CELL_GCM_TEXTURE_A8R8G8B8 (0x{format:X2})",
            (int)GfxImageBaseFormat.Y16X16Float =>
                $"CELL_GCM_TEXTURE_Y16_X16_FLOAT (0x{format:X2})",
            (int)GfxImageBaseFormat.B8 =>
                $"CELL_GCM_TEXTURE_B8 (0x{format:X2})",
            (int)GfxImageBaseFormat.CompressedDxt1 =>
                $"CELL_GCM_TEXTURE_COMPRESSED_DXT1 (0x{format:X2})",
            (int)GfxImageBaseFormat.CompressedDxt23 =>
                $"CELL_GCM_TEXTURE_COMPRESSED_DXT23 (0x{format:X2})",
            (int)GfxImageBaseFormat.CompressedDxt45 =>
                $"CELL_GCM_TEXTURE_COMPRESSED_DXT45 (0x{format:X2})",
            (int)GfxImageBaseFormat.G8B8 =>
                $"CELL_GCM_TEXTURE_G8B8 (0x{format:X2})",
            (int)GfxImageBaseFormat.D8R8G8B8 =>
                $"CELL_GCM_TEXTURE_D8R8G8B8 (0x{format:X2})",
            _ => $"Unknown (0x{format:X2})"
        };
    }

    private static int StripGcmFlags(int format)
    {
        return format is >= 0x80 and <= 0xff
            ? (byte)new GfxImageFormat((byte)format).BaseFormat
            : format;
    }

    private static byte[] DecodeLinear(
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int depth,
        ImagePixelFormat format,
        int rawFormat,
        int byteCount)
    {
        byte[] payload = payloadBytes as byte[] ?? payloadBytes.ToArray();
        int swizzledBytesPerPixel = format switch
        {
            ImagePixelFormat.Bgra32 => 4,
            ImagePixelFormat.Drgb32 => 4,
            ImagePixelFormat.G8B8 => 2,
            // CELL_GCM_TEXTURE_B8 participates in the same RSX Morton/Z-order
            // storage selected by the absence of CELL_GCM_TEXTURE_LN.  Keeping
            // it on the linear path turns the primary lightmap (the per-texel
            // sun/occlusion mask) into horizontal bands.
            // RPCS3's convert_linear_swizzle<T> handles this exact
            // one-byte T case; the PS3 descriptor proves format 0x81 without
            // the linear flag for the authored world primary lightmap.
            ImagePixelFormat.Luminance8 => 1,
            _ => 0
        };
        if (swizzledBytesPerPixel != 0 && IsSwizzledGcmFormat(rawFormat))
        {
            payload = DeswizzleMorton(
                payload.AsSpan(0, byteCount),
                width,
                height,
                depth,
                swizzledBytesPerPixel);
        }
        ReadOnlySpan<byte> data = payload.AsSpan(0, byteCount);
        byte[] pixels = new byte[checked(width * height * depth * 4)];
        switch (format)
        {
            case ImagePixelFormat.Bgra32:
                DecodeBgra32(data, pixels, IsGcmFormat(rawFormat));
                break;
            case ImagePixelFormat.Bgrx32:
                DecodeBgrx32(data, pixels);
                break;
            case ImagePixelFormat.Drgb32:
                DecodeDrgb32(data, pixels);
                break;
            case ImagePixelFormat.G8B8:
                DecodeG8B8(data, pixels);
                break;
            case ImagePixelFormat.Rgb565:
                DecodeRgb565(data, pixels);
                break;
            case ImagePixelFormat.A1Rgb555:
                DecodeA1Rgb555(data, pixels);
                break;
            case ImagePixelFormat.Argb4444:
                DecodeArgb4444(data, pixels);
                break;
            case ImagePixelFormat.Alpha8:
                DecodeAlpha8(data, pixels);
                break;
            case ImagePixelFormat.Luminance8:
                DecodeLuminance8(data, pixels);
                break;
            case ImagePixelFormat.AlphaLuminance8:
                DecodeAlphaLuminance8(data, pixels);
                break;
        }

        return pixels;
    }

    private static byte[] DecodeRg16Float(
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int depth,
        int rawFormat,
        int byteCount)
    {
        byte[] payload = payloadBytes as byte[] ?? payloadBytes.ToArray();
        if (IsSwizzledGcmFormat(rawFormat))
        {
            payload = DeswizzleMorton(
                payload.AsSpan(0, byteCount),
                width,
                height,
                depth,
                bytesPerPixel: 4);
        }

        ReadOnlySpan<byte> source = payload.AsSpan(0, byteCount);
        byte[] result = new byte[byteCount];
        for (int index = 0; index < byteCount; index += 4)
        {
            // PS3 memory is big-endian and CELL_GCM_TEXTURE_Y16_X16_FLOAT
            // packs Y in the high halfword and X in the low halfword. The
            // RG16Float upload expects little-endian X, Y components.
            ushort y = BinaryPrimitives.ReadUInt16BigEndian(source[index..]);
            ushort x = BinaryPrimitives.ReadUInt16BigEndian(source[(index + 2)..]);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(index), x);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(index + 2), y);
        }
        return result;
    }

    private static byte[] DecodeRg16FloatPreview(byte[] rg16Float)
    {
        byte[] rgba = new byte[rg16Float.Length];
        for (int index = 0; index < rg16Float.Length; index += 4)
        {
            ushort x = BinaryPrimitives.ReadUInt16LittleEndian(
                rg16Float.AsSpan(index));
            ushort y = BinaryPrimitives.ReadUInt16LittleEndian(
                rg16Float.AsSpan(index + 2));
            rgba[index] = FloatToUnorm8((float)BitConverter.UInt16BitsToHalf(x));
            rgba[index + 1] = FloatToUnorm8((float)BitConverter.UInt16BitsToHalf(y));
            rgba[index + 2] = 0;
            rgba[index + 3] = byte.MaxValue;
        }
        return rgba;
    }

    private static byte FloatToUnorm8(float value)
    {
        if (!float.IsFinite(value))
            return 0;
        return (byte)MathF.Round(Math.Clamp(value, 0f, 1f) * byte.MaxValue);
    }

    private static void DecodeBgra32(ReadOnlySpan<byte> data, byte[] pixels, bool isGcmFormat)
    {
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (isGcmFormat)
            {
                pixels[index] = data[index + 1];
                pixels[index + 1] = data[index + 2];
                pixels[index + 2] = data[index + 3];
                pixels[index + 3] = data[index];
            }
            else
            {
                pixels[index] = data[index + 2];
                pixels[index + 1] = data[index + 1];
                pixels[index + 2] = data[index];
                pixels[index + 3] = data[index + 3];
            }
        }
    }

    private static void DecodeBgrx32(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = data[index + 2];
            pixels[index + 1] = data[index + 1];
            pixels[index + 2] = data[index];
            pixels[index + 3] = 255;
        }
    }

    private static void DecodeDrgb32(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int index = 0; index < pixels.Length; index += 4)
        {
            // CELL_GCM_TEXTURE_D8R8G8B8 stores [D,R,G,B]. RSX sampling
            // swizzles D to constant one, so D never becomes texture alpha.
            pixels[index] = data[index + 1];
            pixels[index + 1] = data[index + 2];
            pixels[index + 2] = data[index + 3];
            pixels[index + 3] = 255;
        }
    }

    private static void DecodeG8B8(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < pixels.Length / 4; pixelIndex++)
        {
            byte green = data[pixelIndex * 2];
            byte blue = data[pixelIndex * 2 + 1];
            WritePixel(pixels, pixelIndex, new Rgba32(green, green, green, blue));
        }
    }

    private static void DecodeRgb565(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < pixels.Length / 4; pixelIndex++)
            WritePixel(pixels, pixelIndex, FromRgb565(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pixelIndex * 2, 2))));
    }

    private static void DecodeA1Rgb555(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < pixels.Length / 4; pixelIndex++)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pixelIndex * 2, 2));
            WritePixel(
                pixels,
                pixelIndex,
                new Rgba32(
                    Expand5((value >> 10) & 0x1f),
                    Expand5((value >> 5) & 0x1f),
                    Expand5(value & 0x1f),
                    (value & 0x8000) == 0 ? (byte)0 : (byte)255));
        }
    }

    private static void DecodeArgb4444(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < pixels.Length / 4; pixelIndex++)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pixelIndex * 2, 2));
            WritePixel(
                pixels,
                pixelIndex,
                new Rgba32(
                    Expand4((value >> 8) & 0xf),
                    Expand4((value >> 4) & 0xf),
                    Expand4(value & 0xf),
                    Expand4((value >> 12) & 0xf)));
        }
    }

    private static void DecodeAlpha8(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < data.Length; pixelIndex++)
            WritePixel(pixels, pixelIndex, new Rgba32(255, 255, 255, data[pixelIndex]));
    }

    private static void DecodeLuminance8(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < data.Length; pixelIndex++)
        {
            byte luminance = data[pixelIndex];
            WritePixel(pixels, pixelIndex, new Rgba32(luminance, luminance, luminance, 255));
        }
    }

    private static void DecodeAlphaLuminance8(ReadOnlySpan<byte> data, byte[] pixels)
    {
        for (int pixelIndex = 0; pixelIndex < pixels.Length / 4; pixelIndex++)
        {
            byte luminance = data[pixelIndex * 2];
            byte alpha = data[pixelIndex * 2 + 1];
            WritePixel(pixels, pixelIndex, new Rgba32(luminance, luminance, luminance, alpha));
        }
    }

    private static byte[] DecodeBc(
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        ImagePixelFormat format)
    {
        int requiredBytes = GetTopMipSize(width, height, format);
        if (payloadBytes.Count < requiredBytes)
            throw new InvalidDataException($"payload has 0x{payloadBytes.Count:X} byte(s), needs 0x{requiredBytes:X}");

        byte[] payload = payloadBytes as byte[] ?? payloadBytes.ToArray();
        // A runtime payload can contain later mips. The shared decoder expects exactly one.
        return DecodeBcMip(payload.AsSpan(0, requiredBytes), width, height, format);
    }

    private static byte[] DecodeBcMip(ReadOnlySpan<byte> mip, int width, int height, ImagePixelFormat format)
    {
        return format switch
        {
            ImagePixelFormat.Bc1 => ImageBlockCompressionDecoder.DecodeBc1(mip, width, height),
            ImagePixelFormat.Bc2 => ImageBlockCompressionDecoder.DecodeBc2(mip, width, height),
            ImagePixelFormat.Bc3 => ImageBlockCompressionDecoder.DecodeBc3(mip, width, height),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }

    private static Rgba32 FromRgb565(ushort value)
    {
        int r = (value >> 11) & 0x1f;
        int g = (value >> 5) & 0x3f;
        int b = value & 0x1f;
        return new Rgba32(
            (byte)((r << 3) | (r >> 2)),
            (byte)((g << 2) | (g >> 4)),
            (byte)((b << 3) | (b >> 2)),
            255);
    }

    private static void WritePixel(byte[] pixels, int pixelIndex, Rgba32 color)
    {
        int index = pixelIndex * 4;
        pixels[index] = color.R;
        pixels[index + 1] = color.G;
        pixels[index + 2] = color.B;
        pixels[index + 3] = color.A;
    }

    private static byte Expand4(int value)
    {
        return (byte)((value << 4) | value);
    }

    private static byte Expand5(int value)
    {
        return (byte)((value << 3) | (value >> 2));
    }

    private static bool IsGcmFormat(int format)
    {
        return format is >= 0x80 and <= 0xff;
    }

    private static bool IsSwizzledGcmFormat(int format) =>
        IsGcmFormat(format) &&
        !new GfxImageFormat((byte)format).IsLinear;
}
