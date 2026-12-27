using System.Diagnostics;
using IW4.Render.EditorPreview;
using IW4.Render.Navigation;
using IW4.Render.SceneBuilding;
using IW4.Render.Scheduling.Clear;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class WebGpuMapRenderer : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _scene;
    private readonly GpuResources _targets;
    private readonly Buffer* _constants;
    private readonly MapCameraDraws _cameraDraws;
    private readonly Color _clearColor;
    private readonly MapPresentation _presentation;
    private GpuFrameTimer? _timer;
    private readonly MapSunEffects? _sun;
    private readonly MapShadowAtlas _shadows;
    private readonly MapStaticDraws _staticDraws;
    private readonly MapEmissiveDraw[] _emissive;
    private readonly MapFxPlayback? _fx;
    private readonly List<string> _fxDiagnostics = [];
    private readonly List<FxSceneLight> _fxLights = [];
    private readonly MapDynamicDraws? _dynamicDraws;
    private readonly MapShaderEnvironment _environment;
    private readonly MapRenderScene _map;
    private readonly GpuTextures _textures;
    private WebGpuXModelRenderer? _weaponRenderer;
    private bool _showingWeapon;
    private MapFrame _frame;
    private RenderCamera? _lastCamera;
    private bool _animate;
    private long _started;
    private long _lastPresent;
    private MapRenderPixelExtent _size;
    private TextureView* _color;
    private TextureView* _depth;
    private TextureView* _resolved;
    private TextureView* _postSun;
    private WebGPU Api => _gpu.Api;
    internal IReadOnlyList<string> FxDiagnostics => _fxDiagnostics;
    internal double CpuMilliseconds { get; private set; }
    internal double ElapsedMilliseconds { get; private set; }
    internal double? GpuMilliseconds { get; private set; }
    internal bool GpuTimeEstimated => !_gpu.NanosecondTimestamps;

    internal void SetOverlay(MapRenderPixelExtent size, ReadOnlySpan<byte> pixels) =>
        _presentation.SetOverlay(size, pixels);

    internal WebGpuMapRenderer(GpuDevice gpu, MapPipelineCache pipelines, MapRenderScene scene, CancellationToken cancellationToken)
    {
        _gpu = gpu;
        _scene = new GpuResources(gpu);
        _targets = new GpuResources(gpu);
        try
        {
            _frame = MapFrame.Create(scene);
            var clear = MapRenderNormalCameraClearColorProducer.ProduceEditorPreview(
                0, scene.EditorPreviewAtmosphere is { IsEnabled: true } atmosphere
                    ? atmosphere.FogColor : new(0.42f, 0.49f, 0.52f), scene.EditorPreviewActiveFog);
            _clearColor = new Color(clear.Red, clear.Green, clear.Blue, clear.Alpha);
            _constants = _scene.Buffer((ulong)sizeof(MapFrame), BufferUsage.Uniform);
            _map = scene;
            _textures = new GpuTextures(gpu, _scene);
            var lights = MapRenderWorldEvent20SceneLightFrameInputProducer.BuildUnshadowed(
                scene.WorldSource, scene.SceneLightAttenuationTextures)?.Input;
            if (scene.DynamicEntities is { } entities)
                _dynamicDraws = new MapDynamicDraws(entities);
            _shadows = new MapShadowAtlas(gpu, _scene, _textures, scene, lights, _dynamicDraws);
            var models = MapModelBatches.Select(scene, out var emissive);
            var availableModels = models.Concat(emissive).Concat(
                scene.ReceiverVariants?.StaticModels.Values.SelectMany(batches => batches) ?? []).ToArray();
            var atlas = new MapLightingAtlas(_scene, scene, availableModels);
            var materials = new MapMaterials(_scene, scene, atlas, _textures, MapSceneLight.Create(lights));
            _environment = new MapShaderEnvironment(scene.EditorPreviewActiveFog, scene.EditorPreviewLighting,
                scene.EditorPreviewVision, lights, scene.Outdoor);
            var rsx = new MapRsxMaterials(pipelines, _scene, scene, _environment, atlas, _shadows, _textures);
            _staticDraws = new MapStaticDraws(scene, availableModels, atlas);
            _emissive = MapEmissiveDraw.Create(_scene, rsx, emissive);
            if (scene.MapFx is { } mapFx)
            {
                _fxDiagnostics.AddRange(mapFx.Diagnostics);
                var playback = new MapFxPlayback(gpu, _scene, rsx, mapFx.Materials,
                    mapFx.Placements, mapFx.Collision, _fxDiagnostics, mapFx.LitMaterials,
                    markLightmaps: mapFx.MarkLightmaps);
                if (playback.HasDraws) _fx = playback;
                else playback.Dispose();
            }
            _cameraDraws = new MapCameraDraws(gpu, _scene, _constants, scene, models,
                materials, rsx, _shadows, _staticDraws, _dynamicDraws, cancellationToken);
            gpu.Check();
            _sun = MapSunEffects.Create(gpu, _scene, _textures, scene);
            _presentation = new MapPresentation(gpu, _scene, scene);
            // Complete staged uploads before admitting interactive frames.
            Api.QueueSubmit(gpu.Queue, 0, null);
            gpu.Drain();
            gpu.Check();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Equip(WalkWeapon? weapon)
    {
        WebGpuXModelRenderer? replacement = null;
        if (weapon is not null)
        {
            replacement = new WebGpuXModelRenderer(_gpu, new MapViewModelLighting(_map, _environment, _textures));
            try
            {
                replacement.UploadViewModel(weapon, _map.Collision, _fxDiagnostics);
            }
            catch
            {
                replacement.Dispose();
                throw;
            }
        }
        _weaponRenderer?.Dispose();
        _weaponRenderer = replacement;
        // Weapon FX bind scene depth and color on the next drawable.
        _size = default;
    }

    internal bool Render(RenderCamera camera, MapRenderSurfaceExtents extents, bool measure, WalkWeapon? weapon)
    {
        MapRenderPixelExtent host = extents.HostFramebuffer;
        _gpu.Poll();
        Texture* drawable = _gpu.Acquire(host.Width, host.Height);
        if (drawable == null)
            return false;

        // Measure CPU work separately from waiting for a drawable or display sync.
        long now = Stopwatch.GetTimestamp();
        if (measure && _gpu.SupportsGpuTimestamps)
            _timer ??= new GpuFrameTimer(_gpu, _scene);
        GpuFrameTimer? timer = measure ? _timer : null;
        GpuMilliseconds = _timer?.ReadMilliseconds(measure);
        MapRenderPixelExtent size = extents.SceneTarget;
        if (size != _size || _presentation.Format != _gpu.SurfaceFormat)
            Resize(size);

        if (!measure) _presentation.ClearOverlay();
        var descriptor = new CommandEncoderDescriptor();
        CommandEncoder* encoder = Api.DeviceCreateCommandEncoder(_gpu.Device, &descriptor);
        TextureView* display = Api.TextureCreateView(drawable, null);
        try
        {
            _gpu.Check();
            timer?.Begin(encoder);
            TimeSpan elapsed = _lastPresent == 0 ? TimeSpan.FromMilliseconds(10) : Stopwatch.GetElapsedTime(_lastPresent, now);
            if (_lastPresent == 0)
                _started = now;
            bool showWeapon = weapon is not null;
            bool sceneChanged = showWeapon || _showingWeapon || _lastCamera != camera ||
                _shadows.IsFading || _animate || _fx is not null;
            var time = Stopwatch.GetElapsedTime(_started, now);
            if (sceneChanged)
                UpdateScene(encoder, camera, elapsed, time, timer, weapon);
            bool sunChanged = _sun?.Update(camera, _frame.ViewProjection, sceneChanged, (float)elapsed.TotalMilliseconds) == true;
            if (sceneChanged)
            {
                TextureView* target = sunChanged && _sun is { } sun ? sun.SceneColor : _resolved;
                DrawScene(encoder, sunChanged, showWeapon ? null : target, timer);
                if (weapon is not null && _weaponRenderer is { } renderer)
                {
                    renderer.RenderViewModel(encoder, _color, target, size, camera, _frame, time.TotalSeconds, weapon);
                }
            }
            if (sunChanged)
                _sun?.Composite(encoder, _resolved, timer);
            _presentation.Render(encoder, display, sceneChanged || sunChanged, timer);
            _gpu.Submit(encoder);
            timer?.AfterSubmit();
            if (measure)
                CpuMilliseconds = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
            _lastPresent = now;
            _lastCamera = camera;
            _showingWeapon = showWeapon;
            _gpu.Present();
            ElapsedMilliseconds = time.TotalMilliseconds;
            return true;
        }
        finally
        {
            Api.TextureViewRelease(display);
            Api.CommandEncoderRelease(encoder);
        }
    }

    private void Resize(MapRenderPixelExtent size)
    {
        _targets.Dispose();
        _color = _targets.View(_targets.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm,
            _gpu.Samples, TextureUsage.RenderAttachment));
        TextureUsage depthUsage = TextureUsage.RenderAttachment;
        var weaponFx = _weaponRenderer?.WeaponFx;
        bool sampleDepth = _emissive.Length > 0 || _fx is not null || weaponFx is not null;
        if (_sun is not null || sampleDepth)
            depthUsage |= TextureUsage.TextureBinding;
        Texture* depth = _targets.Image(size.Width, size.Height, GpuPipeline.DepthFormat, _gpu.Samples, depthUsage);
        _depth = _targets.View(depth);
        _sun?.Resize(_targets, size, depth);
        _resolved = _targets.View(_targets.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding));
        bool postSun = _emissive.Any(draw => draw.SamplesPostSun) || _fx?.SamplesPostSun == true ||
            weaponFx?.SamplesPostSun == true;
        if (postSun)
            _postSun = _targets.View(_targets.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding));
        else
            _postSun = null;
        TextureView* sampledDepth = sampleDepth
            ? _targets.View(depth, aspect: TextureAspect.DepthOnly) : null;
        Sampler* sceneSampler = postSun ? _targets.LinearSampler() : null;
        foreach (var draw in _emissive)
            draw.Resize(_targets, _constants, sampledDepth, _postSun, sceneSampler);
        _fx?.Resize(_targets, _constants, sampledDepth, _postSun, sceneSampler);
        weaponFx?.Resize(_targets, _constants, sampledDepth, _postSun, sceneSampler);
        _presentation.Resize(_targets, size, _resolved, _gpu.SurfaceFormat);
        _size = size;
        _lastCamera = null;
    }

    private void UpdateScene(CommandEncoder* encoder, RenderCamera camera, TimeSpan elapsed, TimeSpan time,
        GpuFrameTimer? timer, WalkWeapon? weapon)
    {
        if (_lastCamera != camera || (_shadows.IsFading && !_shadows.TryAdvanceFades(elapsed, ref _frame.Shadows)))
        {
            _frame.SetCamera(camera, _size);
            _dynamicDraws?.Update(camera.Position, _frame.ViewProjection);
            _frame.Shadows = _shadows.Render(encoder, camera, _size, elapsed, out var visibility, timer);
            _staticDraws.Update(camera, _frame.ViewProjection, visibility);
            _cameraDraws.Update(camera, visibility);
            _animate = _cameraDraws.Animated || MapEmissiveDraw.AnyVisible(_emissive, _staticDraws, animatedOnly: true);
        }
        _frame.SetTime(time.TotalSeconds);
        if (weapon is not null)
            weapon.Effects.Update(camera, _map.Collision, weapon.Pose.FlashTag * weapon.ViewPlacement, time.TotalMilliseconds);
        _fx?.Update(camera, time.TotalMilliseconds);
        var weaponFx = _weaponRenderer?.WeaponFx;
        weaponFx?.Update(camera, time.TotalMilliseconds, weapon?.Effects.Muzzle);
        _fxLights.Clear();
        if (_fx is not null) _fxLights.AddRange(_fx.Lights);
        if (weaponFx is not null) _fxLights.AddRange(weaponFx.Lights);
        _frame.FxLights.Update(_fxLights, camera.Position, _frame.ViewProjection);
        fixed (MapFrame* frame = &_frame)
            Api.QueueWriteBuffer(_gpu.Queue, _constants, 0, frame, (nuint)sizeof(MapFrame));
    }

    private void DrawScene(CommandEncoder* encoder, bool sunPost, TextureView* target, GpuFrameTimer? timer)
    {
        bool emissive = MapEmissiveDraw.AnyVisible(_emissive, _staticDraws);
        var weaponFx = _weaponRenderer?.WeaponFx;
        bool late = emissive || _fx?.HasLateDraws == true || weaponFx?.HasLateDraws == true;
        bool flash = weaponFx?.HasViewModelDraws == true;
        // With a viewmodel the last pass loads the multisampled scene and resolves both together.
        StoreOp sceneStore = target == null ? StoreOp.Store : StoreOp.Discard;
        TextureView* firstResolve = (late || flash) && _postSun != null ? _postSun : late ? null : target;
        var color = new RenderPassColorAttachment
        {
            View = _color,
            DepthSlice = WebGPU.DepthSliceUndefined,
            ResolveTarget = firstResolve,
            LoadOp = LoadOp.Clear,
            StoreOp = late ? StoreOp.Store : sceneStore,
            ClearValue = _clearColor
        };
        var depth = new RenderPassDepthStencilAttachment
        {
            View = _depth,
            DepthLoadOp = LoadOp.Clear,
            DepthStoreOp = sunPost || late || flash ? StoreOp.Store : StoreOp.Discard,
            DepthClearValue = 1,
            StencilLoadOp = LoadOp.Clear,
            StencilStoreOp = StoreOp.Discard
        };
        var descriptor = new RenderPassDescriptor
        {
            ColorAttachments = &color,
            ColorAttachmentCount = 1,
            DepthStencilAttachment = &depth
        };
        RenderPassEncoder* pass = GpuPipeline.BeginPass(Api, encoder, descriptor, timer);
        _cameraDraws.Draw(pass);
        _fx?.DrawEarly(pass);
        weaponFx?.DrawEarly(pass);
        _sun?.DrawSprite(pass);
        Api.RenderPassEncoderEnd(pass);
        Api.RenderPassEncoderRelease(pass);

        // TU1.14 0x38DE48 draws the sun sprite before the emissive phase.
        if (late)
        {
            color.LoadOp = LoadOp.Load;
            color.StoreOp = sceneStore;
            color.ResolveTarget = target;
            depth = new RenderPassDepthStencilAttachment { View = _depth, DepthReadOnly = true, StencilReadOnly = true };
            pass = Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
            foreach (var draw in _emissive)
                draw.Draw(Api, pass, _staticDraws);
            _fx?.DrawLate(pass);
            weaponFx?.DrawLate(pass);
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }
        _gpu.Check();
    }

    public void Dispose()
    {
        _weaponRenderer?.Dispose();
        _fx?.Dispose();
        _targets.Dispose();
        _scene.Dispose();
    }
}
