using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;
using IW4.Linker.Contracts;
using MapConverter.Game.IW4.PC.Rules;

namespace MapConverter.Game.IW4.PC.Images;

internal sealed class Iw4PcImages(ZipArchive archive)
{
    private readonly Dictionary<string, Iwi6NativeImageCompilation> compiled = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<AssetKey, IReadOnlyList<byte[]>> Parts { get; } = [];

    internal GfxImageAsset FromArchive(string sourceName, TextureSemantic semantic, bool srgb)
    {
        string name = sourceName.TrimStart(',');
        if (compiled.TryGetValue(name, out var existing)) return existing.Image;
        var entry = archive.GetEntry($"images/{name}.iwi");
        if (entry is null) return new GfxImageAsset { Name = "," + name };
        if (entry.Length is < 28 or > 268435456) throw new InvalidDataException($"Invalid IWI length for '{name}'.");
        byte[] bytes = new byte[entry.Length];
        using (Stream source = entry.Open()) source.ReadExactly(bytes);
        var result = Compile(name, bytes, semantic, srgb);
        compiled.Add(name, result);
        if (result.Image.StreamData.Any(part => part.HasStreamingData))
            Parts.Add(AssetKey.FromDefinition(result.Image), result.StreamPartPayloads.Select(part => part.ToArray()).ToArray());
        return result.Image;
    }

    internal (GfxImageAsset Loading, GfxImageAsset Preview) Screens(string name)
    {
        var source = compiled[name];
        var image = source.ToResidentImage();
        int width = image.Width, height = image.Height;
        if (!Iw4PcImageRules.RequiresLinearScreen(image))
            return (source.Image, image);

        if ((long)width * height * 4 > 256 * 1024 * 1024)
            throw new InvalidDataException($"Oversized IW4 PC screen image '{name}'.");
        int size = GfxImagePixelLayout.ComputeMipByteCount(
            GfxImagePixelLayout.BuildFormatKey(image.FormatEncoding, image.TextureRemap), width, height, 1);
        byte[] top = image.PayloadBytes.Take(size).ToArray();
        byte[] rgba = image.FormatEncoding.BaseFormat switch
        {
            GfxImageBaseFormat.CompressedDxt1 => ImageBlockCompressionDecoder.DecodeBc1(top, width, height),
            GfxImageBaseFormat.CompressedDxt23 => ImageBlockCompressionDecoder.DecodeBc2(top, width, height),
            GfxImageBaseFormat.CompressedDxt45 => ImageBlockCompressionDecoder.DecodeBc3(top, width, height),
            _ => throw new NotSupportedException($"Unsupported IW4 PC screen format for '{name}'.")
        };
        var (loading, preview) = Iw4PcImageRules.ScreenPixels(width, height, rgba);
        return (CompileScreen(loading), CompileScreen(preview));

        GfxImageAsset CompileScreen((int Width, int Height, byte[] Pixels) screen) =>
            ImageSourceCompiler.Compile(name, ImageFileDocument.FromRgba(screen.Width, screen.Height, screen.Pixels),
                TextureSemantic.TwoDimensional, image.UseSrgbReads != 0);
    }

    private static Iwi6NativeImageCompilation Compile(string name, ReadOnlySpan<byte> bytes,
        TextureSemantic semantic, bool srgb)
    {
        if (!bytes[..3].SequenceEqual("IWi"u8))
            throw new InvalidDataException($"Invalid IWI signature for '{name}'.");
        if (bytes[3] == 6) return Iwi6NativeImageCompiler.Compile(name, bytes, semantic, srgb);
        if (bytes[3] is not (8 or 9) || bytes.Length < 32)
            throw new NotSupportedException($"Unsupported IWI version {bytes[3]} for '{name}'.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        ushort width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..]);
        ushort height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]);
        ushort depth = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
        if (width == 0 || height == 0 || BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]) != bytes.Length)
            throw new InvalidDataException($"Invalid IWI dimensions or file size for '{name}'.");
        if ((flags & 0x20000) != 0) throw new NotSupportedException($"Unsupported volume texture '{name}'.");
        var layout = (Iwi6Flags)(flags & 3);
        if ((flags & 0x10000) != 0) layout |= Iwi6Flags.CubeMap;
        return Iwi6NativeImageCompiler.CompileMipChain(name, bytes[32..], (Iwi6Format)bytes[8], layout,
            width, height, depth, semantic, srgb);
    }

    internal GfxImageAsset Embedded(string name, ushort width, ushort height, bool cube, byte levels,
        int format, ImageCategory category, ReadOnlySpan<byte> source)
    {
        // D3DFMT_L8 primary lightmaps and D3DFMT_A8R8G8B8 secondary maps/probes.
        int stride = format switch
        {
            50 => 1, 21 => 4,
            _ => throw new NotSupportedException($"Unsupported inline D3D image format 0x{format:X} for '{name}'.")
        };
        if (levels == 0) levels = checked((byte)(1 + BitOperations.Log2(Math.Max(width, height))));
        if (levels > 16 || width == 0 || height == 0) throw new InvalidDataException($"Invalid mip chain in '{name}'.");
        byte native = (byte)(stride == 1 ? GfxImageBaseFormat.B8 : GfxImageBaseFormat.A8R8G8B8);
        uint remap = stride == 1 ? 0x0001a9ffu : 0x0001aae4u;
        int total = GfxImagePixelLayout.ComputePayloadByteCount(new(native), levels, cube, new(remap), width, height, 1);
        int faces = cube ? 6 : 1;
        if (total > source.Length + faces * 127L) throw new InvalidDataException($"Incomplete inline image '{name}'.");
        byte[] payload = new byte[total];
        int offset = 0;
        for (int face = 0; face < faces; face++)
        {
            int dest = face * (total / faces);
            for (int mip = 0; mip < levels; mip++)
            {
                int w = Math.Max(1, width >> mip), h = Math.Max(1, height >> mip);
                int length = checked(w * h * stride);
                byte[] pixels = source.Slice(offset, length).ToArray();
                if (stride == 4) GfxImagePixelLayout.ReverseFourBytePixelOrder(pixels);
                GfxImagePixelLayout.SwizzleMorton2D(pixels, w, h, stride).CopyTo(payload, dest);
                offset += length;
                dest += length;
            }
        }
        if (offset != source.Length) throw new InvalidDataException($"Invalid inline image length for '{name}'.");
        return new GfxImageAsset
        {
            Name = name, Format = native, LevelCount = levels, DimensionCount = GfxImageDimension.TwoDimensional,
            MultiFaceControl = cube ? (byte)1 : (byte)0, TextureControl1 = remap,
            Width = width, Height = height, Depth = 1, MemoryLocation = GfxImageMemoryLocation.Local,
            MapType = cube ? MapType.Cube : MapType.TwoDimensional, TextureSemantic = TextureSemantic.Function,
            Category = category, CardMemory = (uint)total, BaseWidth = width, BaseHeight = height, BaseDepth = 1,
            BaseLevelCount = levels, Cached = GfxImageCached.No, PayloadByteCount = total, PayloadBytes = payload
        };
    }
}
