using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Geometry;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class PreviewPass
{
    private readonly MapSurfaceDraw _program;
    private readonly PreviewVertices _vertices;
    private readonly Buffer* _placement;
    internal RenderPipeline* Pipeline => _program.Pipeline;
    internal BindGroup* Frame { get; set; }

    internal PreviewSurface Surface { get; }
    internal bool SamplesDepth => _program.FrameSamplers.ProcessedFloatZ.HasValue;
    internal bool SamplesPostSun => _program.FrameSamplers.ResolvedPostSun.HasValue;
    internal bool WritesDepth { get; }
    internal bool NeedsTangent { get; }
    internal bool InstancesModels { get; }

    internal PreviewPass(PreviewSurface surface, XModelRenderAuthoredPass packet, MapSurfaceDraw program,
        PreviewEnvironment environment)
    {
        Surface = surface;
        _program = program;
        var lighting = PreviewEnvironment.Lighting(
            MapMaterials.Lighting(packet.ShaderExecution) == MapRenderStaticInstanceLightingPayload.LightProbeAmbient);
        _vertices = surface.AddPass(packet, program, lighting);
        _placement = environment.Placement(lighting);
        InstancesModels = surface.IsFx && FxModelMeshes.Supports(packet);
        WritesDepth = !SamplesDepth && !SamplesPostSun && packet.State is { DepthTestEnabled: true, DepthWriteEnabled: true, BlendEnabled: false };
        NeedsTangent = packet.ShaderExecution.VertexInputs.Any(input =>
            !input.IsDisabledDefaultAttribute && input.Source == MaterialStreamSource.Tangent);
    }

    internal void Draw(WebGPU api, RenderPassEncoder* pass)
    {
        api.RenderPassEncoderSetPipeline(pass, _program.Pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, Frame, 0, null);
        api.RenderPassEncoderSetBindGroup(pass, 1, _program.Material, 0, null);
        Surface.Draw(pass, _vertices, _placement);
    }
}
