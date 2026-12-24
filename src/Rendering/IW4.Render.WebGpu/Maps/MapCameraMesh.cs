using IW4.Render.Geometry;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapCameraMesh(MapSurfaceDraw program, BindGroup* frame,
    Buffer* vertices, Buffer* indices, Buffer* basis = null, MapCameraMesh? depth = null,
    MapRenderStaticInstanceLightingPayload lighting = default)
{
    internal MapCameraMesh? Depth { get; } = depth;
    internal MapRenderStaticInstanceLightingPayload Lighting { get; } = lighting;
    internal bool Animated => program.Animated;

    internal void Bind(WebGPU api, RenderPassEncoder* pass)
    {
        api.RenderPassEncoderSetPipeline(pass, program.Pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, frame, 0, null);
        if (program.Material != null)
            api.RenderPassEncoderSetBindGroup(pass, 1, program.Material, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, vertices, 0, WebGPU.WholeSize);
        if (basis != null)
            api.RenderPassEncoderSetVertexBuffer(pass, 2, basis, 0, WebGPU.WholeSize);
        api.RenderPassEncoderSetIndexBuffer(pass, indices, IndexFormat.Uint32, 0, WebGPU.WholeSize);
    }
}
