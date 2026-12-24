using IW4.Render.Geometry.Shadows;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapShadowMesh
{
    private readonly Buffer* _vertices;
    private readonly Buffer* _indices;
    private readonly ulong _vertexBytes;
    private readonly MapShadowPipeline _pipeline;
    private readonly BindGroup* _mask;

    internal uint IndexCount { get; }

    internal MapShadowMesh(GpuResources resources, GpuTextures textures,
        MapRenderSunShadowCasterGeometry geometry, Textures.Texture? cutout,
        MapShadowPipeline pipeline)
    {
        _pipeline = pipeline;
        _mask = pipeline.Mask(resources, textures, cutout);
        _vertexBytes = (ulong)geometry.Vertices.Count * sizeof(float);
        IndexCount = (uint)geometry.Indices.Count;
        fixed (float* vertices = geometry.VertexSpan)
        fixed (uint* indices = geometry.IndexSpan)
        {
            _vertices = resources.Buffer(_vertexBytes, BufferUsage.Vertex, vertices);
            _indices = resources.Buffer((ulong)IndexCount * sizeof(uint), BufferUsage.Index, indices);
        }
    }

    internal void Bind(WebGPU api, RenderPassEncoder* pass, int tile, ref MapShadowPipeline? active)
    {
        if (active != _pipeline)
        {
            _pipeline.Bind(api, pass, tile);
            active = _pipeline;
        }
        if (_mask != null)
            api.RenderPassEncoderSetBindGroup(pass, 1, _mask, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, _vertexBytes);
        api.RenderPassEncoderSetIndexBuffer(pass, _indices, IndexFormat.Uint32, 0, (ulong)IndexCount * sizeof(uint));
    }
}
