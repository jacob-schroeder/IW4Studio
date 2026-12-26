using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class PreviewTargets(GpuDevice gpu) : IDisposable
{
    private readonly GpuResources _persistent = new(gpu);
    private readonly GpuResources _images = new(gpu);
    private readonly Dictionary<nint, nint> _frameBindings = [];
    private Buffer* _constants;
    private TextureView* _color;
    private TextureView* _depth;
    private TextureView* _receiverDepth;
    private TextureView* _postSun;
    private RenderPipeline* _background;
    private RenderPipeline* _lines;
    private BindGroup* _lineFrame;
    private MapRenderPixelExtent _size;
    private WebGPU Api => gpu.Api;

    internal void Reset()
    {
        _images.Dispose();
        _frameBindings.Clear();
        _size = default;
        _receiverDepth = null;
        _postSun = null;
    }

    internal void Update(RenderCamera camera, int width, int height, float time,
        MapRenderEditorDrawGroup<PreviewPass>[] groups, OutdoorLookup? outdoor)
    {
        var frame = new MapFrame { OutdoorLookup = outdoor?.Matrix ?? default };
        UpdateFrame(camera, new MapRenderPixelExtent(width, height), time, groups, frame, false);
    }

    internal void UpdateFrame(RenderCamera camera, MapRenderPixelExtent size, float time,
        MapRenderEditorDrawGroup<PreviewPass>[] groups, MapFrame frame, bool viewModel)
    {
        if (!float.IsFinite(time))
            throw new ArgumentOutOfRangeException(nameof(time));
        if (_constants == null)
            _constants = _persistent.Buffer((ulong)sizeof(MapFrame), BufferUsage.Uniform);
        if (!viewModel && _lines == null)
            CreateInspectionPipelines();
        if (size != _size)
            Resize(size, groups, viewModel);
        frame.SetCamera(camera, size, eyeRelativeInstances: viewModel);
        frame.SetTime(time);
        Api.QueueWriteBuffer(gpu.Queue, _constants, 0, &frame, (nuint)sizeof(MapFrame));
    }

    private void CreateInspectionPipelines()
    {
        var shader = _persistent.Shader("Graphics.Fullscreen", "Graphics.Checkerboard", "Maps.Frame", "XModel.Inspection");
        RenderState background = RenderState.Default with { HasState = true, DepthTestEnabled = false, DepthWriteEnabled = false };
        _background = GpuPipeline.Create(gpu, _persistent, shader, "vertexMain"u8, "previewBackground"u8,
            [], TextureFormat.Rgba8Unorm, background);
        VertexAttribute position = GpuPipeline.Attribute(0, VertexFormat.Float32x3, 0);
        var layout = new VertexBufferLayout { ArrayStride = (ulong)sizeof(Vector3), AttributeCount = 1, Attributes = &position };
        _lines = GpuPipeline.Create(gpu, _persistent, shader, "inspectionVertex"u8, "inspectionColor"u8,
            [layout], TextureFormat.Rgba8Unorm, RenderState.Default, PrimitiveTopology.LineList);
        _lineFrame = MapFrame.Bind(_persistent, _lines, _constants);
    }

    private void Resize(MapRenderPixelExtent size, MapRenderEditorDrawGroup<PreviewPass>[] groups, bool viewModel)
    {
        Reset();
        _depth = _images.View(_images.Image(size.Width, size.Height, GpuPipeline.DepthFormat,
            gpu.Samples, TextureUsage.RenderAttachment));
        TextureView* sampledDepth = null;
        Sampler* sceneSampler = null;
        foreach (var group in groups)
        {
            foreach (PreviewPass draw in group.AuthoredPasses)
            {
                if (draw.SamplesDepth && sampledDepth == null)
                {
                    var depth = _images.Image(size.Width, size.Height, GpuPipeline.DepthFormat, gpu.Samples,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
                    _receiverDepth = _images.View(depth);
                    sampledDepth = _images.View(depth, aspect: TextureAspect.DepthOnly);
                }
                if (draw.SamplesPostSun && _postSun == null)
                {
                    _postSun = _images.View(_images.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm, 1,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding));
                    sceneSampler = _images.LinearSampler();
                }
                nint pipeline = (nint)draw.Pipeline;
                if (!_frameBindings.TryGetValue(pipeline, out nint frame))
                {
                    frame = (nint)MapFrame.Bind(_images, draw.Pipeline, _constants,
                        draw.SamplesDepth ? sampledDepth : null, draw.SamplesPostSun ? _postSun : null, sceneSampler);
                    _frameBindings.Add(pipeline, frame);
                }
                draw.Frame = (BindGroup*)frame;
            }
        }
        if (!viewModel || _receiverDepth != null || _postSun != null)
            _color = _images.View(_images.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm,
                gpu.Samples, TextureUsage.RenderAttachment));
        _size = size;
    }

    internal void Render(CommandEncoder* encoder, TextureView* target, Color clear, bool checkerboard,
        IReadOnlyList<MapRenderEditorDrawGroup<PreviewPass>> groups, List<PreviewSurface>? lines, bool collision,
        TextureView* sceneColor = null, MapFxPlayback? weaponFx = null)
    {
        // The native resolved post-sun image is full display size. Resolve the
        // opaque preview before particles sample its color or processed depth.
        if (lines is null && (_receiverDepth != null || _postSun != null))
        {
            RenderPassEncoder* opaque = Begin(encoder, _postSun, _receiverDepth == null ? _depth : _receiverDepth,
                clear, checkerboard && _postSun != null);
            DrawGroups(opaque, groups, opaqueOnly: true);
            End(opaque);
        }

        RenderPassEncoder* pass = Begin(encoder, target, _depth, clear, checkerboard, sceneColor);
        try
        {
            if (lines is null)
            {
                DrawGroups(pass, groups, opaqueOnly: false);
                weaponFx?.DrawViewModel(pass);
                return;
            }
            Api.RenderPassEncoderSetPipeline(pass, _lines);
            Api.RenderPassEncoderSetBindGroup(pass, 0, _lineFrame, 0, null);
            foreach (PreviewSurface surface in lines)
                surface.DrawLines(pass, collision);
        }
        finally
        {
            End(pass);
        }
    }

    private void DrawGroups(RenderPassEncoder* pass, IReadOnlyList<MapRenderEditorDrawGroup<PreviewPass>> groups,
        bool opaqueOnly)
    {
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (opaqueOnly && group.Bucket == MapRenderEditorDrawBucket.Translucent)
                continue;
            for (int j = 0; j < group.AuthoredPasses.Count; j++)
            {
                PreviewPass draw = group.AuthoredPasses[j];
                if (!opaqueOnly || draw.WritesDepth)
                    draw.Draw(Api, pass);
            }
        }
    }

    private RenderPassEncoder* Begin(CommandEncoder* encoder, TextureView* target, TextureView* depth, Color clear,
        bool checkerboard, TextureView* sceneColor = null)
    {
        var color = new RenderPassColorAttachment
        {
            View = sceneColor == null ? _color : sceneColor, DepthSlice = WebGPU.DepthSliceUndefined, ResolveTarget = target,
            LoadOp = sceneColor == null ? LoadOp.Clear : LoadOp.Load, StoreOp = StoreOp.Discard, ClearValue = clear
        };
        var stencil = new RenderPassDepthStencilAttachment
        {
            View = depth, DepthLoadOp = LoadOp.Clear, DepthClearValue = 1,
            DepthStoreOp = depth == _receiverDepth ? StoreOp.Store : StoreOp.Discard,
            StencilLoadOp = LoadOp.Clear, StencilStoreOp = StoreOp.Discard
        };
        var descriptor = new RenderPassDescriptor
        {
            ColorAttachments = &color, ColorAttachmentCount = 1, DepthStencilAttachment = &stencil
        };
        var pass = Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
        if (checkerboard)
        {
            Api.RenderPassEncoderSetPipeline(pass, _background);
            Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        }
        return pass;
    }

    private void End(RenderPassEncoder* pass)
    {
        Api.RenderPassEncoderEnd(pass);
        Api.RenderPassEncoderRelease(pass);
    }

    public void Dispose()
    {
        Reset();
        _persistent.Dispose();
    }
}
