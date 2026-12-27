using System.Numerics;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

// Animated camera geometry uses the scene vertex layout without baked lightmaps.
internal sealed unsafe class DynamicSceneVertices(GpuDevice gpu) : IDisposable
{
    private readonly GpuResources _buffers = new(gpu);
    private Buffer* _vertices;
    private Buffer* _lightmapUvs;
    private uint _capacity;

    internal void Upload(ReadOnlySpan<SceneVertex> vertices)
    {
        if (vertices.IsEmpty) return;
        if (vertices.Length > _capacity)
        {
            _buffers.Dispose();
            _capacity = BitOperations.RoundUpToPowerOf2((uint)vertices.Length);
            _vertices = _buffers.Buffer(_capacity * (ulong)sizeof(SceneVertex), BufferUsage.Vertex);
            _lightmapUvs = _buffers.Buffer(_capacity * (ulong)sizeof(Vector2), BufferUsage.Vertex);
        }
        fixed (SceneVertex* source = vertices)
            gpu.Api.QueueWriteBuffer(gpu.Queue, _vertices, 0, source, (nuint)vertices.Length * (nuint)sizeof(SceneVertex));
    }

    internal void Bind(RenderPassEncoder* pass)
    {
        gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, WebGPU.WholeSize);
        gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 1, _lightmapUvs, 0, WebGPU.WholeSize);
    }

    public void Dispose() => _buffers.Dispose();
}
