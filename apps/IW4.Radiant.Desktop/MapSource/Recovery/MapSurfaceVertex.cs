using System.Buffers.Binary;
using System.Numerics;
using IW4.Game.Codecs.GfxMap;
using IW4.Game.Math;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal readonly record struct MapSurfaceVertex(Vector3 Position, Vector2 Texture, Vector2 Lightmap, Vector4 Color)
{
    internal Vector3 Normal { get; private init; }
    internal byte LightmapPage { get; private init; }
    private ReadOnlyMemory<byte> ExtraLayer { get; init; }

    // A smooth surface may look faceted after triangulation. Keep its vertex
    // normals as evidence against converting it into a hard-edged brush.
    internal bool Follows(Vector3 faceNormal) => Vector3.Dot(Normal, faceNormal) >= 0.9999f;

    internal bool CanShareCorner(MapSurfaceVertex other) =>
        Position == other.Position && Color == other.Color && LightmapPage == other.LightmapPage &&
        ExtraLayer.Span.SequenceEqual(other.ExtraLayer.Span) &&
        (Normal == other.Normal || Follows(other.Normal)) &&
        Close(Texture, other.Texture) && Close(Lightmap, other.Lightmap);

    private static bool Close(Vector2 a, Vector2 b)
    {
        // Compiling adjacent faces can round the same UV independently. Allow
        // only a few float steps, never a whole repeat at a texture seam.
        const float precision = 4 * 1.1920929e-7f;
        Vector2 error = Vector2.Abs(a - b);
        Vector2 limit = Vector2.Clamp(Vector2.Max(Vector2.Abs(a), Vector2.Abs(b)) * precision,
            new Vector2(precision), new Vector2(0.00002f));
        return error.X <= limit.X && error.Y <= limit.Y;
    }

    internal Vector2 OverlayTexture(int offset)
    {
        ReadOnlySpan<byte> uv = ExtraLayer.Span[(offset - WorldVertexCodec.LayerStride)..];
        return new(Read(uv), Read(uv[sizeof(float)..]));
    }

    // The base PS3 layer matches WorldVertexCodec.WriteVertex even on multi-layer surfaces.
    internal static MapSurfaceVertex Read(ReadOnlySpan<byte> position, ReadOnlyMemory<byte> layer,
        byte lightmapPage, Matrix4x4 transform)
    {
        ReadOnlySpan<byte> bytes = layer.Span;
        Vector3 point = new(Read(position), Read(position[4..]), Read(position[8..]));
        point = Vector3.Transform(point, transform);
        if (!BrushGeometry.IsFinite(point)) throw new InvalidDataException("Invalid brush model vertex.");
        var packed = new PackedSigned11_11_10(BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]));
        Vector3 normal = Vector3.TransformNormal(packed.DecodeRsxNormalized(), transform);
        return new(point, new(Read(bytes[4..]), Read(bytes[8..])), new(Read(bytes[12..]), Read(bytes[16..])),
            new Vector4(bytes[0], bytes[1], bytes[2], bytes[3]) / 255)
        {
            Normal = normal == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(normal),
            LightmapPage = lightmapPage,
            ExtraLayer = layer[WorldVertexCodec.LayerStride..]
        };
    }

    private static float Read(ReadOnlySpan<byte> bytes)
    {
        float value = BinaryPrimitives.ReadSingleBigEndian(bytes);
        return float.IsFinite(value) ? value : throw new InvalidDataException("A world vertex has a non-finite attribute.");
    }
}
