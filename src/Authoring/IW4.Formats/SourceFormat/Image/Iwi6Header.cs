using System.Buffers.Binary;

namespace IW4.Formats.SourceFormat.Image;

internal enum Iwi6Format : byte
{
    Rgba = 0x01, Rgb = 0x02, LuminanceAlpha = 0x03, Luminance = 0x04,
    Alpha = 0x05, Dxt1 = 0x0b, Dxt3 = 0x0c, Dxt5 = 0x0d
}

[Flags]
internal enum Iwi6Flags : byte
{
    NoPicMip = 0x01, NoMipMaps = 0x02, CubeMap = 0x04, Volume = 0x08,
    LegacyNormals = 0x20, ClampU = 0x40, ClampV = 0x80
}

internal readonly record struct Iwi6Header(
    Iwi6Format Format, Iwi6Flags Flags, ushort Width, ushort Height,
    ushort Depth, uint[] FileSizeForPicmip)
{
    internal const int Size = 0x1c;

    internal static Iwi6Header Read(ReadOnlySpan<byte> source, string name)
    {
        if (source.Length < Size)
            throw new InvalidDataException($"IWI6 image '{name}' is shorter than its 0x1C-byte header.");
        if (source[0] != 'I' || source[1] != 'W' || source[2] != 'i')
            throw new InvalidDataException($"Invalid IWI magic in '{name}'.");
        if (source[3] != 6)
            throw new NotSupportedException($"Image '{name}' has IWI version {source[3]}. IW3 requires version 6.");
        ushort width = BinaryPrimitives.ReadUInt16LittleEndian(source[6..]);
        ushort height = BinaryPrimitives.ReadUInt16LittleEndian(source[8..]);
        ushort depth = BinaryPrimitives.ReadUInt16LittleEndian(source[10..]);
        if (width == 0 || height == 0 || depth == 0)
            throw new InvalidDataException($"IWI6 image '{name}' has a zero dimension.");
        var sizes = new uint[4];
        for (int index = 0; index < sizes.Length; index++)
            sizes[index] = BinaryPrimitives.ReadUInt32LittleEndian(source[(12 + index * 4)..]);
        return new Iwi6Header((Iwi6Format)source[4], (Iwi6Flags)source[5],
            width, height, depth, sizes);
    }

    internal void Write(Span<byte> target)
    {
        "IWi"u8.CopyTo(target);
        target[3] = 6;
        target[4] = (byte)Format;
        target[5] = (byte)Flags;
        BinaryPrimitives.WriteUInt16LittleEndian(target[6..], Width);
        BinaryPrimitives.WriteUInt16LittleEndian(target[8..], Height);
        BinaryPrimitives.WriteUInt16LittleEndian(target[10..], Depth);
        for (int index = 0; index < 4; index++)
            BinaryPrimitives.WriteUInt32LittleEndian(target[(12 + index * 4)..], FileSizeForPicmip[index]);
    }
}
