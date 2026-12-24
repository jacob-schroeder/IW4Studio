namespace IW4.Render.Geometry;

public sealed record MapRenderInstancedSolidBatch(
    float[] Vertices,
    uint[] Indices,
    IReadOnlyList<MapRenderStaticModelInstance> Instances);
