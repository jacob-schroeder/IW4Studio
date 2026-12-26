using IW4.Render.WebGpu.Shaders;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapSurfaceDraw(RenderPipeline* pipeline, BindGroup* material,
    int[]? inputs = null, bool animated = false, RsxFrameSamplers frameSamplers = default,
    MapSurfaceDraw? depth = null, FxCloudMesh? cloudMesh = null)
{
    internal RenderPipeline* Pipeline { get; } = pipeline;
    internal BindGroup* Material { get; set; } = material;
    internal int[]? Inputs { get; } = inputs;
    internal RsxFrameSamplers FrameSamplers { get; } = frameSamplers;
    internal MapSurfaceDraw? Depth { get; } = depth;
    internal FxCloudMesh? CloudMesh { get; } = cloudMesh;
    internal bool Animated { get; } = animated;
}
