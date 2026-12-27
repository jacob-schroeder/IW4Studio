using System.Numerics;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneVertexBuffers
{
    // Draws can begin at any vertex, including after a line list. Each page
    // includes enough of the next page to finish a triangle at its last vertex.
    private const int Overlap = 2;
    private readonly List<(nint Vertices, nint LightmapUvs)> _pages = [];
    private readonly int _pageStride;

    internal SceneVertexBuffers(GpuDevice gpu)
    {
        var limits = new SupportedLimits();
        if (!gpu.Api.DeviceGetLimits(gpu.Device, &limits))
            throw new InvalidOperationException("WebGPU could not report the device buffer limit.");
        ulong capacity = limits.Limits.MaxBufferSize / (ulong)sizeof(SceneVertex);
        if (capacity <= Overlap)
            throw new NotSupportedException("The WebGPU buffer limit cannot hold one triangle.");
        _pageStride = (int)Math.Min(capacity, int.MaxValue) - Overlap;
    }

    internal void Upload(GpuResources resources, ReadOnlySpan<SceneVertex> vertices, ReadOnlySpan<Vector2> lightmapUvs)
    {
        _pages.Clear();
        fixed (SceneVertex* positions = vertices)
        fixed (Vector2* uvs = lightmapUvs)
        {
            for (int start = 0; start < vertices.Length; start += _pageStride)
            {
                int count = Math.Min(_pageStride + Overlap, vertices.Length - start);
                var geometry = resources.Buffer((ulong)count * (ulong)sizeof(SceneVertex), BufferUsage.Vertex, positions + start);
                var lightmaps = resources.Buffer((ulong)count * (ulong)sizeof(Vector2), BufferUsage.Vertex, uvs + start);
                _pages.Add(((nint)geometry, (nint)lightmaps));
            }
        }
    }

    internal void Draw(WebGPU api, RenderPassEncoder* pass, in SceneDraw draw, ref int boundPage)
    {
        int primitive = draw.Lines ? 2 : 3;
        int end = draw.Start + draw.Count;
        for (int start = draw.Start; start < end;)
        {
            int page = Math.DivRem(start, _pageStride, out int offset);
            if (page != boundPage)
            {
                var buffers = _pages[page];
                api.RenderPassEncoderSetVertexBuffer(pass, 0, (Buffer*)buffers.Vertices, 0, WebGPU.WholeSize);
                api.RenderPassEncoderSetVertexBuffer(pass, 1, (Buffer*)buffers.LightmapUvs, 0, WebGPU.WholeSize);
                boundPage = page;
            }
            int available = _pageStride + Overlap - offset;
            int count = Math.Min(end - start, available - available % primitive);
            api.RenderPassEncoderDraw(pass, (uint)count, 1, (uint)offset, 0);
            start += count;
        }
    }
}
