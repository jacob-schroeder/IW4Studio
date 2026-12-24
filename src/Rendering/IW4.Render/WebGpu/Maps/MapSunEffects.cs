using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Render.Techniques;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapSunEffects
{
    private const TextureUsage SampledTarget = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;
    private readonly GpuDevice _gpu;
    private readonly Sunflare _sun;
    private readonly Vector3 _direction;
    private readonly BindGroupEntry _constants;
    private readonly BindGroupEntry _history;
    private readonly RenderPipeline* _sprite;
    private readonly BindGroup* _spriteFrame;
    private readonly BindGroup* _spriteMaterial;
    private readonly RenderPipeline* _visibility;
    private readonly RenderPipeline* _composite;
    private readonly BindGroup* _flareMaterial;
    private readonly TextureView* _intensities;
    private readonly float _maxFade;
    private MapSunFrame _frame;
    private BindGroup* _visibilityBindings;
    private BindGroup* _compositeBindings;
    private Vector2 _queryBounds;
    private bool _canIlluminate;
    private float _remainingFade;

    internal TextureView* SceneColor { get; private set; }

    internal static MapSunEffects? Create(GpuDevice gpu, GpuResources resources, GpuTextures textures, MapRenderScene scene)
    {
        if (scene.WorldSource?.World.Sun is not { HasValidData: true, SunFxPosition: [float x, float y, float z] } sun ||
            (scene.SunSprite is null && scene.SunFlare is null && sun.BlindMaxDarken <= 0))
            return null;

        Vector3 direction = RenderCoordinateConverter.GameToRenderPosition(new Vector3(x, y, z));
        float length = direction.Length();
        return length > 0 && float.IsFinite(length)
            ? new MapSunEffects(gpu, resources, textures, scene, sun, direction / length)
            : null;
    }

    private MapSunEffects(GpuDevice gpu, GpuResources resources, GpuTextures textures, MapRenderScene scene,
        Sunflare sun, Vector3 direction)
    {
        _gpu = gpu;
        _sun = sun;
        _direction = direction;
        _frame = MapSunFrame.Create(scene, sun);
        ShaderModule* shader = resources.Shader("Graphics.Fullscreen", "Graphics.RsxTexture", "Maps.Sun");
        _constants = new BindGroupEntry
        {
            Buffer = resources.Buffer((ulong)sizeof(MapSunFrame), BufferUsage.Uniform),
            Size = (ulong)sizeof(MapSunFrame)
        };

        if (scene.SunSprite is { } sprite && sun.SpriteSize > 0)
        {
            var state = RenderState.Default with
            {
                HasState = true, DepthWriteEnabled = false, ColorMask = RsxColorMask.Rgb,
                BlendEnabled = true, BlendDestinationRgb = RsxBlendFactor.One
            };
            _sprite = GpuPipeline.Create(gpu, resources, shader, "spriteVertex"u8, "spriteFragment"u8, [],
                TextureFormat.Rgba8Unorm, state, PrimitiveTopology.TriangleStrip);
            _spriteFrame = resources.Bind(_sprite, 0, [_constants]);
            _spriteMaterial = BindMaterial(_sprite, sprite);
        }

        if (scene.SunFlare is null && sun.BlindMaxDarken <= 0)
            return;

        _maxFade = Math.Max(Math.Max(sun.FlareFadeInTime, sun.FlareFadeOutTime),
            Math.Max(Math.Max(sun.BlindFadeInTime, sun.BlindFadeOutTime), Math.Max(sun.GlareFadeInTime, sun.GlareFadeOutTime)));
        _history = new BindGroupEntry
        {
            Binding = 2, Buffer = resources.Buffer(16, BufferUsage.Storage), Size = 16
        };
        _intensities = resources.View(resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1, SampledTarget));
        _visibility = GpuPipeline.Create(gpu, resources, shader, "vertexMain"u8, "visibility"u8, [], TextureFormat.Rgba8Unorm);
        _composite = GpuPipeline.Create(gpu, resources, shader, "vertexMain"u8,
            scene.SunFlare is null ? "blind"u8 : "flare"u8, [], TextureFormat.Rgba8Unorm);
        if (scene.SunFlare is { } flare)
            _flareMaterial = BindMaterial(_composite, flare);

        BindGroup* BindMaterial(RenderPipeline* pipeline, Texture texture)
        {
            Span<BindGroupEntry> image = stackalloc BindGroupEntry[2];
            textures.Bind(image, 0, texture);
            return resources.Bind(pipeline, 1, image);
        }
    }

    internal void Resize(GpuResources targets, MapRenderPixelExtent size, Silk.NET.WebGPU.Texture* depth)
    {
        if (_visibility == null)
            return;

        // 0x395710 extends the query eight pixels either side of the projected sun.
        _queryBounds = new Vector2(1 + 16f / size.Width, 1 + 16f / size.Height);
        SceneColor = targets.View(targets.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm, 1, SampledTarget));
        _visibilityBindings = targets.Bind(_visibility, 0, [
            _constants,
            new BindGroupEntry { Binding = 1, TextureView = targets.View(depth, aspect: TextureAspect.DepthOnly) },
            _history
        ]);
        ReadOnlySpan<BindGroupEntry> composite = [
            _constants,
            new BindGroupEntry { Binding = 3, TextureView = SceneColor },
            new BindGroupEntry { Binding = 4, TextureView = _intensities }
        ];
        _compositeBindings = targets.Bind(_composite, 0, _flareMaterial == null ? composite[1..] : composite);
    }

    internal bool Update(RenderCamera camera, Matrix4x4 viewProjection, bool sceneChanged, float milliseconds)
    {
        if (sceneChanged)
        {
            _frame.Project(_sun, _direction, camera, viewProjection);
            bool wasVisible = _canIlluminate;
            _canIlluminate = _visibility != null && _frame.CanIlluminate(_queryBounds, _flareMaterial != null);
            // A settled view still owns fade history when the sun leaves the viewport.
            if (_canIlluminate || wasVisible)
                _remainingFade = _maxFade;
        }

        bool post = (sceneChanged && _canIlluminate) || _remainingFade > 0;
        if (post || sceneChanged && _sprite != null && _frame.DrawSprite)
        {
            _frame.Advance(milliseconds, sceneChanged);
            fixed (MapSunFrame* frame = &_frame)
                _gpu.Api.QueueWriteBuffer(_gpu.Queue, _constants.Buffer, 0, frame, (nuint)sizeof(MapSunFrame));
        }
        _remainingFade = Math.Max(0, _remainingFade - milliseconds);
        return post;
    }

    internal void DrawSprite(RenderPassEncoder* pass)
    {
        if (_sprite == null || !_frame.DrawSprite)
            return;
        WebGPU api = _gpu.Api;
        api.RenderPassEncoderSetPipeline(pass, _sprite);
        api.RenderPassEncoderSetBindGroup(pass, 0, _spriteFrame, 0, null);
        api.RenderPassEncoderSetBindGroup(pass, 1, _spriteMaterial, 0, null);
        api.RenderPassEncoderDraw(pass, 4, 1, 0, 0);
    }

    internal void Composite(CommandEncoder* encoder, TextureView* resolved, GpuFrameTimer? timer)
    {
        GpuPipeline.DrawFullscreen(_gpu.Api, encoder, _intensities, _visibility, _visibilityBindings, timer: timer);
        GpuPipeline.DrawFullscreen(_gpu.Api, encoder, resolved, _composite, _compositeBindings, _flareMaterial);
    }
}
