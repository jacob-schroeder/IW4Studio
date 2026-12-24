using System.Numerics;
using IW4.Render.Geometry;
using IW4.Render.Materials;
using IW4.Render.Techniques;

namespace IW4.Render.WebGpu.Maps;

// One authored pass of a single surface. Keep the batch-local range or instance
// with its program. Allocated receivers can have different index and vertex slabs.
internal readonly record struct MapCameraPass(
    MapRenderTexturedBatch? World,
    MapRenderInstancedTexturedBatch? Model,
    int Index,
    int DynamicEntity = -1)
{
    internal MapCameraMesh? Mesh { get; init; }
    internal MaterialPassIdentity Identity => World?.Pass ?? ModelBatch.Pass;
    internal RenderState State => World?.State ?? ModelBatch.State;
    internal byte Light => World?.SceneLightIndex ?? ModelBatch.SceneLightIndex;
    internal int Start => World?.PickRanges[Index].FirstIndex ?? 0;
    internal int Count => World?.PickRanges[Index].IndexCount ?? ModelBatch.Indices.Length;
    internal MapRenderInstancedTexturedBatch ModelBatch =>
        Model ?? throw new InvalidOperationException("Expected a model camera pass.");
    internal MapRenderStaticModelInstance Instance => ModelBatch.Instances[Index];

    internal Vector3 Center()
    {
        var vertices = World?.Vertices ?? ModelBatch.Vertices;
        var indices = World?.Indices ?? ModelBatch.Indices;
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (uint index in indices.AsSpan(Start, Count))
        {
            int offset = checked((int)index * MapRenderScene.TexturedVertexFloatCount);
            var position = new Vector3(vertices.AsSpan(offset, 3));
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }
        Vector3 center = (minimum + maximum) * 0.5f;
        if (World is not null)
            return center;

        var instance = Instance;
        Vector4 point = new(center, 1);
        return new Vector3(Vector4.Dot(point, instance.TransformRow0),
            Vector4.Dot(point, instance.TransformRow1), Vector4.Dot(point, instance.TransformRow2));
    }
}
