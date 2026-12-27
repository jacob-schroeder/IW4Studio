using System.Numerics;
using IW4.Render.Geometry;
using IW4.Render.Transforms;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxMarkPoint(Vector3 Offset, Vector2 LightmapUv)
{
    internal static FxMarkPoint Read(MapRenderTexturedBatch batch, int index, Vector3 center)
    {
        int start = checked((int)batch.Indices[index] * MapRenderScene.TexturedVertexFloatCount);
        var position = new Vector3(batch.Vertices.AsSpan(start, 3));
        var uv = new Vector2(batch.Vertices.AsSpan(start + MapRenderScene.TexturedLightmapUvOffset, 2));
        return new FxMarkPoint(RenderCoordinateConverter.RenderToGamePosition(position) - center, uv);
    }

    internal static FxMarkPoint Lerp(FxMarkPoint a, FxMarkPoint b, float fraction) =>
        new(Vector3.Lerp(a.Offset, b.Offset, fraction), Vector2.Lerp(a.LightmapUv, b.LightmapUv, fraction));
}
