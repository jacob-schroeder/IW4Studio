using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Transforms;

namespace IW4.Render.Geometry;

internal sealed class WorldVertexDecoder(
    IReadOnlyList<byte> stream0,
    IReadOnlyList<byte> stream1,
    VertexSource? texCoord,
    VertexSource? blendWeights,
    VertexSource? lightmapTexCoord = null,
    VertexSource? normal = null)
{
    public bool HasTexCoord => texCoord.HasValue;
    public bool HasLightmapTexCoord =>
        lightmapTexCoord is { } source && IsLightmapTexCoordSource(source);

    public bool TryReadTexCoord(GfxSurface surface, int surfaceIndex, out Vector2 value)
    {
        return TryReadTexCoord(
            texCoord,
            surface,
            surfaceIndex,
            out value);
    }

    public bool TryReadLightmapTexCoord(
        GfxSurface surface,
        int surfaceIndex,
        out Vector2 value)
    {
        if (lightmapTexCoord is not { } source ||
            !IsLightmapTexCoordSource(source))
        {
            value = default;
            return false;
        }

        return TryReadTexCoord(
            source,
            surface,
            surfaceIndex,
            out value);
    }

    private bool TryReadTexCoord(
        VertexSource? vertexSource,
        GfxSurface surface,
        int surfaceIndex,
        out Vector2 value)
    {
        value = default;
        if (vertexSource is not { } source)
            return false;

        if (source.IsDisabledDefaultAttribute)
        {
            value = Vector2.Zero;
            return true;
        }

        int offset = source.GetOffset(surface.Triangles, surfaceIndex);
        IReadOnlyList<byte>? bytes = GetStream(source.StreamIndex);
        if (bytes is null ||
            offset < 0 ||
            !VertexElementDecoder.TryReadBackendTexCoord(
                bytes,
                offset,
                source.FormatByte0,
                source.FormatByte1,
                source.ComponentA,
                source.ComponentB,
                out float u,
                out float v))
        {
            return false;
        }

        value = source.ApplyTransform(u, v);
        return true;
    }

    public bool TryReadNormal(
        GfxSurface surface,
        int surfaceIndex,
        out Vector3 value)
    {
        value = default;
        if (normal is not { } source ||
            source.IsDisabledDefaultAttribute ||
            !IsNormalSource(source))
        {
            return false;
        }

        int offset = source.GetOffset(surface.Triangles, surfaceIndex);
        IReadOnlyList<byte>? bytes = GetStream(source.StreamIndex);
        if (bytes is null || !RsxVertexElementDecoder.TryDecode(
                bytes, offset, source.FormatByte0, source.FormatByte1, out Vector4 decoded, out _))
        {
            return false;
        }

        var gameNormal = new Vector3(decoded.X, decoded.Y, decoded.Z);
        Vector3 renderNormal =
            RenderCoordinateConverter.GameToRenderPosition(gameNormal);
        float lengthSquared = renderNormal.LengthSquared();
        if (!RenderNumerics.IsFinite(renderNormal) ||
            !float.IsFinite(lengthSquared) ||
            lengthSquared <= 1e-12f)
        {
            return false;
        }

        value = renderNormal / MathF.Sqrt(lengthSquared);
        return RenderNumerics.IsFinite(value);
    }

    public bool TryReadBlendWeights(GfxSurface surface, int surfaceIndex, out Vector4 value)
    {
        value = Vector4.Zero;
        if (blendWeights is not { } source)
            return false;

        int offset = source.GetOffset(surface.Triangles, surfaceIndex);
        IReadOnlyList<byte>? bytes = GetStream(source.StreamIndex);
        if (bytes is null || offset < 0 || offset + 4 > bytes.Count)
            return false;

        // RSX type 0x04 is the packed four-byte vertex color/control input.
        // Preserve byte order here; individual shader-family swizzles remain
        // a fallback until their RSX instructions are mapped.
        value = new Vector4(
            bytes[offset] / 255f,
            bytes[offset + 1] / 255f,
            bytes[offset + 2] / 255f,
            bytes[offset + 3] / 255f);
        return true;
    }

    private IReadOnlyList<byte>? GetStream(byte streamIndex)
    {
        return streamIndex switch
        {
            0 => stream0,
            1 => stream1,
            _ => null
        };
    }

    private static bool IsLightmapTexCoordSource(VertexSource source) =>
        source.FormatByte0 == 4 &&
        source.FormatByte1 == RsxVertexElementType.Float32 &&
        source.ComponentA == 2 &&
        source.ComponentB == 3;

    private static bool IsNormalSource(VertexSource source) =>
        source.FormatByte0 == 1 &&
        source.FormatByte1 ==
            RsxVertexElementType.Signed11_11_10Normalized;
}
