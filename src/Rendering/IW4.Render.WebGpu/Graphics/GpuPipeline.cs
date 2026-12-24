using IW4.Render.Techniques;
using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Graphics;

internal static unsafe class GpuPipeline
{
    internal const TextureFormat DepthFormat = TextureFormat.Depth24PlusStencil8;

    internal static VertexAttribute Attribute(uint location, VertexFormat format, uint floatOffset) =>
        new() { ShaderLocation = location, Format = format, Offset = floatOffset * sizeof(float) };

    internal static RenderPassEncoder* BeginPass(WebGPU api, CommandEncoder* encoder,
        RenderPassDescriptor descriptor, GpuFrameTimer? timer, bool lastPass = false)
    {
        if (timer is not null && timer.TryGetWrites(lastPass, out var writes))
            descriptor.TimestampWrites = &writes;
        return api.CommandEncoderBeginRenderPass(encoder, &descriptor);
    }

    internal static void DrawFullscreen(
        WebGPU api, CommandEncoder* encoder, TextureView* target, RenderPipeline* pipeline,
        BindGroup* bindings, BindGroup* material = null, GpuFrameTimer? timer = null, bool lastPass = false)
    {
        var color = new RenderPassColorAttachment
        {
            View = target,
            DepthSlice = WebGPU.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store
        };
        var descriptor = new RenderPassDescriptor { ColorAttachments = &color, ColorAttachmentCount = 1 };
        RenderPassEncoder* pass = BeginPass(api, encoder, descriptor, timer, lastPass);
        api.RenderPassEncoderSetPipeline(pass, pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, bindings, 0, null);
        if (material != null)
            api.RenderPassEncoderSetBindGroup(pass, 1, material, 0, null);
        api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        api.RenderPassEncoderEnd(pass);
        api.RenderPassEncoderRelease(pass);
    }

    internal static RenderPipeline* Create(
        GpuDevice gpu,
        GpuResources resources,
        ShaderModule* shader,
        ReadOnlySpan<byte> vertexEntry,
        ReadOnlySpan<byte> fragmentEntry,
        ReadOnlySpan<VertexBufferLayout> buffers,
        TextureFormat format,
        RenderState? rasterState = null,
        PrimitiveTopology topology = PrimitiveTopology.TriangleList,
        ShaderModule* fragmentShader = null,
        PipelineLayout* layout = null,
        uint? samples = null)
    {
        RenderState state = rasterState ?? RenderState.Default;
        bool depthOnly = format == TextureFormat.Depth24Plus;
        DepthStencilState depth = GpuRenderState.Depth(state);
        if (depthOnly)
            depth.Format = format;
        BlendState blend = state.BlendEnabled ? GpuRenderState.Blend(state) : default;
        var color = new ColorTargetState
        {
            Format = format,
            WriteMask = GpuRenderState.ColorMask(state),
            Blend = state.BlendEnabled ? &blend : null
        };

        fixed (VertexBufferLayout* layouts = buffers)
        fixed (byte* vertex = vertexEntry)
        fixed (byte* fragment = fragmentEntry)
        {
            var fragmentState = new FragmentState
            {
                Module = fragmentShader == null ? shader : fragmentShader,
                EntryPoint = fragment,
                TargetCount = depthOnly ? 0u : 1u,
                Targets = depthOnly ? null : &color
            };
            var descriptor = new RenderPipelineDescriptor
            {
                Layout = layout,
                Vertex = new VertexState
                {
                    Module = shader,
                    EntryPoint = vertex,
                    Buffers = layouts,
                    BufferCount = (nuint)buffers.Length
                },
                Primitive = new PrimitiveState
                {
                    Topology = topology,
                    FrontFace = FrontFace.Ccw,
                    CullMode = GpuRenderState.CullMode(state)
                },
                Multisample = new MultisampleState
                {
                    Count = samples ?? (rasterState.HasValue && !depthOnly ? gpu.Samples : 1),
                    Mask = uint.MaxValue
                },
                DepthStencil = rasterState.HasValue ? &depth : null,
                Fragment = fragmentEntry.IsEmpty ? null : &fragmentState
            };
            RenderPipeline* pipeline = gpu.Api.DeviceCreateRenderPipeline(gpu.Device, &descriptor);
            if (pipeline == null)
                throw new InvalidOperationException("WebGPU could not create a render pipeline.");
            resources.Own(() => gpu.Api.RenderPipelineRelease(pipeline));
            gpu.Check();
            return pipeline;
        }
    }
}
