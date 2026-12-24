using System.Numerics;
using IW4.Render.Geometry;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxModelInstance(
    FxPreviewVertex[] Vertices, StaticModelPlacement Placement, Vector4 Color)
{
    internal void AppendTriangles(List<FxPreviewVertex> output)
    {
        foreach (var vertex in Vertices)
        {
            Vector3 position = Placement.Origin + Placement.Rotate(vertex.Position);
            Vector3 normal = Placement.Rotate(vertex.Normal);
            if (normal.LengthSquared() > 0) normal = Vector3.Normalize(normal);
            Vector3 tangent = vertex.HasTangent ? Vector3.Normalize(Placement.Rotate(vertex.Tangent)) : default;
            output.Add(new FxPreviewVertex(position, normal, vertex.Uv, vertex.Color * Color,
                tangent, vertex.HasTangent, vertex.PositionW));
        }
    }
}
