using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapFxDraw : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly XModelRenderAuthoredPass _packet;
    private readonly MapSurfaceDraw _program;
    private readonly PreviewVertices _vertices;
    private readonly Buffer* _placement;
    private readonly Vector4 _lighting;
    private BindGroup* _frame;
    private BindGroup* _viewModelFrame;

    internal bool SamplesPostSun => _program.FrameSamplers.ResolvedPostSun.HasValue;
    internal bool SamplesDepth => _program.FrameSamplers.ProcessedFloatZ.HasValue;
    internal bool NeedsTangent { get; }
    internal bool InstancesModels { get; }

    internal MapFxDraw(GpuDevice gpu, GpuResources resources, XModelRenderAuthoredPass packet,
        MapSurfaceDraw program, Buffer* placement, Vector4 lighting)
    {
        _gpu = gpu;
        _resources = resources;
        _packet = packet;
        _program = program;
        _placement = placement;
        _lighting = lighting;
        InstancesModels = FxModelMeshes.Supports(packet);
        _vertices = new PreviewVertices(gpu, resources, packet, program, fx: true, lighting);
        NeedsTangent = packet.ShaderExecution.VertexInputs.Any(input =>
            !input.IsDisabledDefaultAttribute && input.Source == IW4.Game.Assets.TechniqueSet.MaterialStreamSource.Tangent);
    }

    internal void Resize(GpuResources targets, Buffer* constants, Buffer* viewModelConstants, TextureView* depth,
        TextureView* postSun, Sampler* sampler)
    {
        if (!SamplesDepth) depth = null;
        if (!SamplesPostSun) postSun = null;
        _frame = MapFrame.Bind(targets, _program.Pipeline, constants, depth, postSun, sampler);
        if (viewModelConstants != null)
            _viewModelFrame = MapFrame.Bind(targets, _program.Pipeline, viewModelConstants, depth, postSun, sampler);
    }

    internal bool Update(ReadOnlySpan<FxPreviewVertex> vertices, FxDrawBatch batch,
        RenderCamera camera, out string blocker)
    {
        if (!_vertices.PrepareFx(vertices, batch, camera, out blocker)) return false;
        _vertices.Upload();
        return true;
    }

    internal MapFxDraw CreateStream()
    {
        var stream = new MapFxDraw(_gpu, _resources, _packet, _program, _placement, _lighting);
        stream._frame = _frame;
        stream._viewModelFrame = _viewModelFrame;
        return stream;
    }

    internal void Draw(RenderPassEncoder* pass, bool viewModel = false)
    {
        WebGPU api = _gpu.Api;
        api.RenderPassEncoderSetPipeline(pass, _program.Pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, viewModel ? _viewModelFrame : _frame, 0, null);
        api.RenderPassEncoderSetBindGroup(pass, 1, _program.Material, 0, null);
        _vertices.DrawFx(pass, _placement);
    }

    public void Dispose() => _vertices.Dispose();
}
