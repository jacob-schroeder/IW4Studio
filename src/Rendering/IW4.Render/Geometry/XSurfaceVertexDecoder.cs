using IW4.Game.Codecs.XModel;
using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.XModel;
using IW4.Render.Materials;
using IW4.Render.Shaders;

namespace IW4.Render.Geometry;

/// <summary>
/// Decodes the recovered PS3 static-XSurface vertex streams described by
/// backend source-table row 2 (the static-model-cache declaration).
/// </summary>
internal sealed class XSurfaceVertexDecoder
{
    internal const int RsxVertexInputCount = 16;
    internal const int RsxVertexInputComponentCount = 4;
    internal const int BackendRow =
        (int)MaterialVertexDeclarationType.StaticModelCache;
    internal const MaterialStreamSource DefaultTexCoordSource =
        MaterialStreamSource.TexCoord0;

    private const MaterialStreamSource ColorSource =
        MaterialStreamSource.Color;
    private const MaterialStreamSource NormalSource =
        MaterialStreamSource.Normal;
    private const MaterialStreamSource TangentSource =
        MaterialStreamSource.Tangent;
    private const RsxVertexElementType PackedDirectionRsxType =
        RsxVertexElementType.Signed11_11_10Normalized;
    private readonly VertexSource _texCoord;

    private XSurfaceVertexDecoder(VertexSource texCoord)
    {
        _texCoord = texCoord;
    }

    internal static bool TryCreate(
        MaterialStreamSource texCoordSource,
        out XSurfaceVertexDecoder? decoder)
    {
        decoder = null;
        if (!WorldVertexLayout.TryGetSource(
                BackendRow,
                texCoordSource,
                out WorldVertexSource source))
        {
            return false;
        }

        if (WorldVertexLayout.TryGetStreamStride(
                BackendRow,
                source.StreamIndex,
                out byte stride))
        {
            decoder = new XSurfaceVertexDecoder(new VertexSource(
                source.StreamIndex,
                stride,
                source.ByteOffset,
                source.ComponentCount,
                source.RsxType));
            return true;
        }

        if (!source.IsUnavailableSourceTuple)
            return false;

        decoder = new XSurfaceVertexDecoder(new VertexSource(
            source.StreamIndex,
            0,
            source.ByteOffset,
            source.ComponentCount,
            source.RsxType));
        return true;
    }

    internal static UvRoute CreateUvRoute(MaterialStreamSource texCoordSource)
    {
        if (!WorldVertexLayout.TryGetSource(
                BackendRow,
                texCoordSource,
                out WorldVertexSource source) ||
            !WorldVertexLayout.TryGetStreamStride(
                BackendRow,
                source.StreamIndex,
                out byte stride))
        {
            return UvRoute.StaticModel(texCoordSource);
        }

        UvBaseMode baseMode = source.StreamIndex == 1
            ? UvBaseMode.Stream1ZeroBase
            : UvBaseMode.Stream0LocalIndexOnly;
        return new UvRoute(
            "static model tc0",
            MaterialVertexDeclarationType.StaticModelCache.ToString(),
            texCoordSource,
            source.StreamIndex,
            stride,
            source.ByteOffset,
            source.ComponentCount,
            source.RsxType,
            baseMode,
            0,
            1,
            1f,
            1f,
            0f,
            0f);
    }

    internal static bool TryReadRsxVertexInputs(
        XSurface surface,
        int vertexIndex,
        IReadOnlyList<ShaderVertexInputBinding> bindings,
        Span<Vector4> values,
        out string blocker)
    {
        if (values.Length != RsxVertexInputCount)
        {
            throw new ArgumentException(
                $"RSX vertex input destination must contain exactly {RsxVertexInputCount} values.",
                nameof(values));
        }

        values.Fill(new Vector4(0f, 0f, 0f, 1f));
        blocker = string.Empty;
        foreach (ShaderVertexInputBinding binding in bindings)
        {
            int destination = (byte)binding.Destination;
            if (destination >= values.Length)
            {
                blocker = $"dest0x{destination:X2}:OUT_OF_RANGE";
                return false;
            }
            if (binding.IsDisabledDefaultAttribute)
                continue;
            if (binding.StreamIndex > 1)
            {
                blocker =
                    $"dest0x{destination:X2}:STREAM{binding.StreamIndex}_UNAVAILABLE";
                return false;
            }

            int offset;
            try
            {
                offset = checked(
                    vertexIndex * binding.Stride + binding.Offset);
            }
            catch (OverflowException)
            {
                blocker =
                    $"dest0x{destination:X2}:VERTEX_OFFSET_OVERFLOW";
                return false;
            }
            IReadOnlyList<byte> stream = binding.StreamIndex == 0
                ? surface.Verts0
                : surface.Verts1;
            if (!RsxVertexElementDecoder.TryDecode(
                    stream,
                    offset,
                    binding.ComponentCount,
                    binding.RsxType,
                    out Vector4 value,
                    out string decodeBlocker))
            {
                blocker =
                    $"dest0x{destination:X2}:{decodeBlocker}:offset0x{offset:X}";
                return false;
            }
            values[destination] = value;
        }

        return bindings.Count > 0;
    }

    internal static bool TryReadTriangleIndices(
        XSurface surface,
        int triangleIndex,
        out (int First, int Second, int Third) indices)
    {
        if (!TryGetTriangle(surface, triangleIndex, out indices))
            return false;
        return indices.First < surface.VertCount &&
               indices.Second < surface.VertCount &&
               indices.Third < surface.VertCount;
    }

    internal static bool TryGetTriangle(
        XSurface surface,
        int triangleIndex,
        out (int First, int Second, int Third) indices)
    {
        indices = default;
        if ((uint)triangleIndex >= (uint)(surface.TriIndices.Count / 3))
            return false;
        int offset = triangleIndex * 3;

        // PS3 default_mp.elf 0x003A5F20-0x003A5F64 submits the authored
        // index span directly to the RSX draw emitter, including repeated indices.
        indices = (surface.TriIndices[offset],
                   surface.TriIndices[offset + 1],
                   surface.TriIndices[offset + 2]);
        return true;
    }

    internal static bool TryReadPosition(
        XSurface surface,
        int vertexIndex,
        out Vector3 value)
    {
        return XSurfaceVertexCodec.TryReadReasonablePosition(
            surface.Verts0,
            vertexIndex,
            out value);
    }

    internal bool TryReadTexCoord(
        XSurface surface,
        int vertexIndex,
        out Vector2 value)
    {
        value = default;
        if (_texCoord.IsDisabledDefaultAttribute)
        {
            value = Vector2.Zero;
            return true;
        }

        if (!TryGetVertexOffset(
                vertexIndex,
                _texCoord.Stride,
                _texCoord.Offset,
                out int offset))
        {
            return false;
        }

        IReadOnlyList<byte>? bytes = _texCoord.StreamIndex switch
        {
            0 => surface.Verts0,
            1 => surface.Verts1,
            _ => null
        };
        if (_texCoord.StreamIndex == 1 && _texCoord.Offset == 4 &&
            _texCoord.FormatByte0 == 2 &&
            _texCoord.FormatByte1 == RsxVertexElementType.Float16)
            return XSurfaceVertexCodec.TryReadUv0(surface.Verts1, vertexIndex, out value);
        if (bytes is null ||
            !VertexElementDecoder.TryReadBackendTexCoord(
                bytes,
                offset,
                _texCoord.FormatByte0,
                _texCoord.FormatByte1,
                componentA: 0,
                componentB: 1,
                out float u,
                out float v))
        {
            return false;
        }

        value = new Vector2(u, v);
        return true;
    }

    internal bool TryReadColor(
        XSurface surface,
        int vertexIndex,
        out Vector4 value)
    {
        value = Vector4.One;
        if (!TryGetSource(ColorSource, out VertexSource source) ||
            source.FormatByte0 != 4 ||
            source.FormatByte1 != RsxVertexElementType.Unsigned8Normalized ||
            !TryGetVertexOffset(
                vertexIndex,
                source.Stride,
                source.Offset,
                out int offset))
        {
            return false;
        }

        IReadOnlyList<byte>? bytes = source.StreamIndex switch
        {
            0 => surface.Verts0,
            1 => surface.Verts1,
            _ => null
        };
        if (source.StreamIndex == 1 && source.Offset == 0)
            return XSurfaceVertexCodec.TryReadColor(surface.Verts1, vertexIndex, out value);
        if (bytes is null ||
            bytes.Count < 4 ||
            offset > bytes.Count - 4)
        {
            return false;
        }

        value = new Vector4(
            bytes[offset] / 255f,
            bytes[offset + 1] / 255f,
            bytes[offset + 2] / 255f,
            bytes[offset + 3] / 255f);
        return true;
    }

    internal bool TryReadNormal(
        XSurface surface,
        int vertexIndex,
        out Vector3 value)
    {
        value = default;
        return TryGetSource(NormalSource, out VertexSource source) &&
            source.StreamIndex == 1 && source.Offset == 8 &&
            source.FormatByte0 == 1 && source.FormatByte1 == PackedDirectionRsxType &&
            XSurfaceVertexCodec.TryReadNormal(surface.Verts1, vertexIndex, out value);
    }

    internal bool TryReadTangent(
        XSurface surface,
        int vertexIndex,
        out Vector3 value)
    {
        value = default;
        return TryGetSource(TangentSource, out VertexSource source) &&
            source.StreamIndex == 1 && source.Offset == 12 &&
            source.FormatByte0 == 1 && source.FormatByte1 == PackedDirectionRsxType &&
            XSurfaceVertexCodec.TryReadTangent(surface.Verts1, vertexIndex, out value);
    }

    private static bool TryGetSource(
        MaterialStreamSource sourceSlot,
        out VertexSource source)
    {
        source = default;
        if (!WorldVertexLayout.TryGetSource(
                BackendRow,
                sourceSlot,
                out WorldVertexSource backendSource) ||
            !WorldVertexLayout.TryGetStreamStride(
                BackendRow,
                backendSource.StreamIndex,
                out byte stride))
        {
            return false;
        }

        source = new VertexSource(
            backendSource.StreamIndex,
            stride,
            backendSource.ByteOffset,
            backendSource.ComponentCount,
            backendSource.RsxType);
        return true;
    }

    private static bool TryGetVertexOffset(
        int vertexIndex,
        int stride,
        int attributeOffset,
        out int offset)
    {
        offset = -1;
        if (vertexIndex < 0 || stride <= 0 || attributeOffset < 0)
            return false;

        long candidate = (long)vertexIndex * stride + attributeOffset;
        if (candidate > int.MaxValue)
            return false;

        offset = (int)candidate;
        return true;
    }
}
