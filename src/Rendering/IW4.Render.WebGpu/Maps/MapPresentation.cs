using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapPresentation
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _scene;
    private readonly ShaderModule* _shader;
    private readonly Sampler* _sampler;
    private readonly BindGroupEntry _post;
    private readonly float _radius;
    private readonly RenderPipeline* _setup;
    private readonly RenderPipeline* _blur;
    private RenderPipeline* _display;
    private BindGroup* _displayBindings;
    private BindGroup* _setupBindings;
    private BindGroup*[] _filters = [];
    private TextureView* _first;
    private TextureView* _second;

    internal TextureFormat Format { get; private set; }

    internal MapPresentation(GpuDevice gpu, GpuResources resources, MapRenderScene scene)
    {
        _gpu = gpu;
        _scene = resources;
        _shader = resources.Shader("Graphics.Fullscreen", "Graphics.RsxTexture", "Maps.Present");
        _sampler = resources.LinearSampler();

        MapRenderEditorPreviewEffectivePostState? post = ResolvePost(scene);
        _post = CreatePostConstants(resources, post);
        if (post is { UsesGlow: true })
        {
            _radius = post.Glow.Values.Radius;
            _setup = Pipeline("setup"u8, TextureFormat.Rgba8Unorm);
            _blur = Pipeline("blur"u8, TextureFormat.Rgba8Unorm);
        }
    }

    private static MapRenderEditorPreviewEffectivePostState? ResolvePost(MapRenderScene scene)
    {
        if (scene.EditorPreviewEffectivePost is { } captured)
            return captured;
        if (scene.EditorPreviewVision?.Vision is not { } vision || scene.WorldSource is not { } world)
            return null;

        // Offline preview assumes the immediate VisionSetNaked values and registered
        // renderer defaults. Keep this estimate local to the preview.
        return MapRenderEditorPreviewEffectivePostStateEvaluator.Evaluate(
            world.AssetPoolRevisionAtConstruction,
            new MapRenderEditorPreviewPostRuntimeSnapshot(0,
                new MapRenderEditorPreviewRefDefPostState(vision.Film, vision.Glow),
                MapRenderEditorPreviewRendererPostDvars.RegisteredDefault));
    }

    private static BindGroupEntry CreatePostConstants(
        GpuResources resources, MapRenderEditorPreviewEffectivePostState? post)
    {
        Span<Vector4> rows = stackalloc Vector4[6];
        rows.Clear();
        if (post is not null)
        {
            var film = MapRenderEditorPreviewFilmCodeConstantProducer.Produce(post.Film.Values, post.Film.Mixer);
            for (int i = 0; i < film.Count; i++)
                rows[i] = film[i].Value;
            rows[5].X = post.SelectsPostFxColor2 ? 2 : 1;
            if (post.UsesGlow)
            {
                var glow = MapRenderEditorPreviewGlowCodeConstantProducer.Produce(post.Glow.Values);
                rows[4] = glow[0].Value;
                rows[5].Y = glow[1].Value.W;
            }
        }
        return Constants(resources, 2, rows);
    }

    internal void Resize(GpuResources targets, MapRenderPixelExtent size, TextureView* source, TextureFormat format)
    {
        if (Format != format)
        {
            bool srgb = format is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb;
            _display = Pipeline(srgb ? "displaySrgb"u8 : "display"u8, format);
            Format = format;
        }

        TextureView* glow = _radius > 0 ? PrepareGlow(targets, size, source) : source;
        _displayBindings = targets.Bind(_display, 0, [
            new BindGroupEntry { TextureView = source },
            new BindGroupEntry { Binding = 1, Sampler = _sampler },
            _post,
            new BindGroupEntry { Binding = 3, TextureView = glow }
        ]);
    }

    private TextureView* PrepareGlow(GpuResources targets, MapRenderPixelExtent size, TextureView* source)
    {
        Span<MapRenderEditorPreviewGlowFilterPass> passes =
            stackalloc MapRenderEditorPreviewGlowFilterPass[MapRenderEditorPreviewGlowFilterPlanner.MaximumGaussianPassCount];
        int count = size.Width < 4 || size.Height < 4 ? 0 :
            MapRenderEditorPreviewGlowFilterPlanner.Generate(_radius, size.Width, size.Height, passes);
        _first = GlowTarget(targets, size);
        _second = count == 0 ? null : GlowTarget(targets, size);
        _setupBindings = BindInput(targets, _setup, source, _post);
        _filters = new BindGroup*[count];
        Span<Vector4> rows = stackalloc Vector4[MapRenderEditorPreviewGlowFilterPlanner.MaximumTapHalfCount + 1];
        for (int i = 0; i < count; i++)
        {
            ref readonly MapRenderEditorPreviewGlowFilterPass pass = ref passes[i];
            rows.Clear();
            for (int tap = 0; tap < pass.TapHalfCount; tap++)
                rows[tap] = pass.GetTap(tap);
            rows[^1].X = pass.TapHalfCount;
            _filters[i] = BindInput(targets, _blur, GlowOutput(i), Constants(targets, 4, rows));
        }
        return GlowOutput(count);
    }

    internal void Render(CommandEncoder* encoder, TextureView* display, bool sceneChanged)
    {
        if (sceneChanged && _radius > 0)
        {
            GpuPipeline.DrawFullscreen(_gpu.Api, encoder, _first, _setup, _setupBindings);
            for (int i = 0; i < _filters.Length; i++)
                GpuPipeline.DrawFullscreen(_gpu.Api, encoder, GlowOutput(i + 1), _blur, _filters[i]);
        }
        GpuPipeline.DrawFullscreen(_gpu.Api, encoder, display, _display, _displayBindings);
    }

    private TextureView* GlowOutput(int filterCount) => (filterCount & 1) == 0 ? _first : _second;

    private RenderPipeline* Pipeline(ReadOnlySpan<byte> fragment, TextureFormat format) =>
        GpuPipeline.Create(_gpu, _scene, _shader, "vertexMain"u8, fragment, [], format);

    private static TextureView* GlowTarget(GpuResources targets, MapRenderPixelExtent size) =>
        targets.View(targets.Image(Math.Max(1, size.Width >> 2), Math.Max(1, size.Height >> 2),
            TextureFormat.Rgba8Unorm, 1, TextureUsage.RenderAttachment | TextureUsage.TextureBinding));

    private BindGroup* BindInput(
        GpuResources targets, RenderPipeline* pipeline, TextureView* source, BindGroupEntry constants) =>
        targets.Bind(pipeline, 0, [
            new BindGroupEntry { TextureView = source },
            new BindGroupEntry { Binding = 1, Sampler = _sampler },
            constants
        ]);

    private static BindGroupEntry Constants(GpuResources resources, uint binding, ReadOnlySpan<Vector4> rows)
    {
        ulong size = (ulong)(rows.Length * sizeof(Vector4));
        fixed (Vector4* values = rows)
        {
            Buffer* buffer = resources.Buffer(size, BufferUsage.Uniform, values);
            return new BindGroupEntry { Binding = binding, Buffer = buffer, Size = size };
        }
    }
}
