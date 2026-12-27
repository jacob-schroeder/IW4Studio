using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Radiant.Desktop.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct SceneVertex(Vector3 position, Vector3 normal, Vector2 uv, Vector4 color, byte sunIndex = 1,
    Vector4 overlayUvs = default)
{
    internal SceneVertex(Vector3 position, Vector3 normal, Vector2 uv, Vector3 color)
        : this(position, normal, uv, new Vector4(color, 1)) { }
    internal readonly Vector3 Position = position;
    internal readonly Vector3 Normal = normal;
    internal readonly Vector2 Uv = uv;
    internal readonly Vector4 Color = color;
    internal readonly Vector4 OverlayUvs = overlayUvs;
    // Source triangles keep the compiler's sunlight owner even when a material batch spans stages.
    internal readonly byte SunIndex = sunIndex;

    internal static unsafe VertexBufferLayout Layout(VertexAttribute* attributes, bool terrain = false)
    {
        attributes[0] = GpuPipeline.Attribute(0, VertexFormat.Float32x3, 0);
        attributes[1] = GpuPipeline.Attribute(1, VertexFormat.Float32x3, 3);
        attributes[2] = GpuPipeline.Attribute(2, VertexFormat.Float32x2, 6);
        attributes[3] = GpuPipeline.Attribute(3, VertexFormat.Float32x4, 8);
        if (terrain) attributes[4] = GpuPipeline.Attribute(5, VertexFormat.Float32x4, 12);
        return new VertexBufferLayout
        {
            ArrayStride = (ulong)sizeof(SceneVertex),
            StepMode = VertexStepMode.Vertex,
            AttributeCount = terrain ? 5u : 4u,
            Attributes = attributes
        };
    }

    internal static Vector3 TriangleCenter(ReadOnlySpan<SceneVertex> vertices, int index) =>
        (vertices[index].Position + vertices[index + 1].Position + vertices[index + 2].Position) / 3;

    internal SceneVertex Transform(in Matrix4x4 transform, in Matrix4x4 normalTransform)
    {
        Vector3 normal = Vector3.TransformNormal(Normal, normalTransform);
        if (normal.LengthSquared() > 0.000001f)
            normal = Vector3.Normalize(normal);
        return new SceneVertex(Vector3.Transform(Position, transform), normal, Uv, Color, SunIndex, OverlayUvs);
    }

    internal SceneVertex WithSunIndex(byte index) => new(Position, Normal, Uv, Color, index, OverlayUvs);
}
