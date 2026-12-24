using System.Buffers.Binary;
using System.Numerics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Math;

namespace IW4.Render.Geometry;

internal static class RsxVertexElementDecoder
{
    internal static bool TryDecode(
        ReadOnlySpan<byte> stream,
        int offset,
        byte componentCount,
        RsxVertexElementType type,
        out Vector4 value,
        out string blocker)
    {
        value = Vector4.UnitW;
        int size = ByteCount(componentCount, type);
        if (!IsReadable(stream.Length, offset, size, type, "STREAM0", out blocker))
            return false;

        value = Decode(stream.Slice(offset, size), componentCount, type);
        return true;
    }

    internal static bool TryDecode(
        IReadOnlyList<byte> stream,
        int offset,
        byte componentCount,
        RsxVertexElementType type,
        out Vector4 value,
        out string blocker,
        string streamName = "STREAM")
    {
        value = Vector4.UnitW;
        int size = ByteCount(componentCount, type);
        if (!IsReadable(stream.Count, offset, size, type, streamName, out blocker))
            return false;

        if (stream is byte[] bytes)
        {
            value = Decode(bytes.AsSpan(offset, size), componentCount, type);
            return true;
        }

        Span<byte> element = size <= 16 ? stackalloc byte[size] : new byte[size];
        for (int index = 0; index < size; index++)
            element[index] = stream[offset + index];
        value = Decode(element, componentCount, type);
        return true;
    }

    private static bool IsReadable(
        int length,
        int offset,
        int size,
        RsxVertexElementType type,
        string streamName,
        out string blocker)
    {
        if (size <= 0 || offset < 0)
        {
            blocker = $"TYPE0x{(byte)type:X2}_OR_OFFSET_INVALID";
            return false;
        }
        if (offset > length - size)
        {
            blocker = $"{streamName}_RANGE_END0x{(long)offset + size:X}_SIZE0x{length:X}";
            return false;
        }

        blocker = string.Empty;
        return true;
    }

    private static int ByteCount(byte componentCount, RsxVertexElementType type) => type switch
    {
        RsxVertexElementType.Signed16Normalized or
        RsxVertexElementType.Float16 or
        RsxVertexElementType.Signed16Unnormalized => componentCount * 2,
        RsxVertexElementType.Float32 => componentCount * 4,
        RsxVertexElementType.Unsigned8Normalized or
        RsxVertexElementType.Unsigned8Unnormalized => componentCount,
        RsxVertexElementType.Signed11_11_10Normalized => 4,
        _ => 0
    };

    private static Vector4 Decode(ReadOnlySpan<byte> bytes, byte componentCount, RsxVertexElementType type)
    {
        if (type == RsxVertexElementType.Signed11_11_10Normalized)
        {
            Vector3 packed = new PackedSigned11_11_10(
                BinaryPrimitives.ReadUInt32BigEndian(bytes)).DecodeRsxNormalized();
            return new Vector4(packed, 1f);
        }

        var decoded = Vector4.UnitW;
        for (int component = 0; component < componentCount && component < 4; component++)
        {
            decoded[component] = type switch
            {
                RsxVertexElementType.Signed16Normalized =>
                    (BinaryPrimitives.ReadInt16BigEndian(bytes[(component * 2)..]) + 0.5f) / 32767.5f,
                RsxVertexElementType.Float32 =>
                    BinaryPrimitives.ReadSingleBigEndian(bytes[(component * 4)..]),
                RsxVertexElementType.Float16 =>
                    (float)BitConverter.UInt16BitsToHalf(
                        BinaryPrimitives.ReadUInt16BigEndian(bytes[(component * 2)..])),
                RsxVertexElementType.Unsigned8Normalized => bytes[component] / 255f,
                RsxVertexElementType.Signed16Unnormalized =>
                    BinaryPrimitives.ReadInt16BigEndian(bytes[(component * 2)..]),
                RsxVertexElementType.Unsigned8Unnormalized => bytes[component],
                _ => 0f
            };
        }

        return decoded;
    }
}
