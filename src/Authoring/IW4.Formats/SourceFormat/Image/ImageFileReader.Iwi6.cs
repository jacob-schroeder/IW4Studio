namespace IW4.Formats.SourceFormat.Image;

internal static partial class ImageFileReader
{
    // PC mod tools store the smallest mip first, with all six cubemap faces
    // contiguous at each level. A thumbnail only needs one of these levels.
    internal static ImageSourceMipLevel ReadIwi6Mip(Stream source, long fileLength, int maximumDimension, ImageFileShape expectedShape)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDimension, 1);
        var reader = new ImageStreamReader(source, "IWI6");
        if (reader.ReadByte("magic") != 'I' || reader.ReadByte("magic") != 'W' || reader.ReadByte("magic") != 'i')
            throw new InvalidDataException("Invalid IWI image signature.");
        byte version = reader.ReadByte("version");
        if (version != 6) throw new NotSupportedException($"Expected a CoD4 IWI6 image, found IWI version {version}.");
        byte storedFormat = reader.ReadByte("pixel format");
        byte flags = reader.ReadByte("flags");
        int width = ReadDimension(reader.ReadUInt16("width"), "IWI6 width");
        int height = ReadDimension(reader.ReadUInt16("height"), "IWI6 height");
        int depth = ReadDimension(reader.ReadUInt16("depth"), "IWI6 depth");
        if ((flags & 8) != 0 || depth != 1) throw new NotSupportedException("IWI6 volume previews are unsupported.");
        ImageFileShape shape = (flags & 4) != 0 ? ImageFileShape.Cube : ImageFileShape.TwoDimensional;
        if (shape != expectedShape) throw new InvalidDataException($"Expected a {expectedShape} image, found a {shape} IWI6.");
        if (shape == ImageFileShape.Cube && width != height) throw new InvalidDataException("IWI6 cube faces must be square.");
        Span<uint> fileSizes = stackalloc uint[4];
        for (int i = 0; i < fileSizes.Length; i++) fileSizes[i] = reader.ReadUInt32("picmip file size");
        int lastMip = 0;
        if ((flags & 2) == 0)
            for (int size = 1; size < Math.Max(width, height); size *= 2) lastMip++;
        int selected = 0;
        while (selected < lastMip && (Math.Max(width, height) >> selected) > maximumDimension) selected++;
        if (storedFormat is >= 6 and <= 10)
            return ReadIwi6WaveletMip(reader, fileLength, shape, width, height, lastMip, selected, storedFormat, fileSizes);
        PixelEncoding encoding = IwiPixelEncoding(storedFormat, version);
        int faces = shape == ImageFileShape.Cube ? 6 : 1;
        const int headerSize = 28;
        long end = headerSize, start = end;
        for (int mip = lastMip; mip >= 0; mip--)
        {
            if (mip == selected) start = end;
            end += (long)faces * EncodedSurfaceSize(Math.Max(1, width >> mip), Math.Max(1, height >> mip), encoding);
            if (mip < fileSizes.Length && fileSizes[mip] != end)
                throw new InvalidDataException($"IWI6 mip {mip} ends at {end}, but its header declares {fileSizes[mip]}.");
        }
        if (end != fileLength) throw new InvalidDataException("IWI6 payload length does not match its mip chain.");
        MipLayout layout = CreateMipLayouts(Math.Max(1, width >> selected), Math.Max(1, height >> selected),
            1, 1, encoding, shape)[0];
        if (source.CanSeek) source.Position = start;
        else
        {
            // IWD entries are deflate streams. Discard smaller mips without
            // inflating the full-size texture when the browser requests a thumbnail.
            Span<byte> scratch = stackalloc byte[8192];
            for (long remaining = start - headerSize; remaining > 0; remaining -= scratch.Length)
                source.ReadExactly(scratch[..(int)Math.Min(remaining, scratch.Length)]);
        }
        byte[] encoded = reader.ReadBytes(layout.TotalEncodedByteCount, "selected mip");
        return CreateMipLevel(layout, DecodeSurfaces(encoded, layout, encoding), shape);
    }
}
