namespace IW4.Render.Geometry;

internal sealed record PreparedWorldSurfaceMesh(
    List<float> Vertices,
    List<float> RsxVertexInputs,
    List<uint> Indices,
    bool RsxVertexInputsReady,
    string RsxVertexInputBlocker,
    int UvFailedTriangles,
    bool LightmapUvReady);
