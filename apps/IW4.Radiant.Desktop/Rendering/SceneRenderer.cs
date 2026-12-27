using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Codecs.GfxMap;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using IW4.Render.EditorPreview;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneRenderer
{
    private GpuDevice? _gpu;
    private GpuPreviewTarget? _preview;
    private GpuResources? _permanent;
    private GpuResources? _sceneResources;
    private GpuResources? _targets;
    private GpuResources? _bindings;
    private SceneMaterialTextures? _textures;
    private SceneCompiledLightmaps? _compiledLightmaps;
    private SceneFilmPreview? _film;
    private ScenePipelines? _pipelines;
    private RenderPipeline* _sunPipeline;
    private RenderPipeline* _localShadowPipeline;
    private Buffer* _frameBuffer;
    private SceneVertexBuffers? _vertexBuffers;
    private SceneVertexBuffers VertexBuffers => _vertexBuffers ??
        throw new InvalidOperationException("Camera vertex buffers are unavailable.");
    private readonly Dictionary<nint, nint> _frameGroups = [];
    private BindGroup* _sunFrameGroup;
    private TextureView* _sunShadowView;
    private TextureView* _localShadowView;
    private Sampler* _sunShadowSampler;
    private Matrix4x4 _sunViewProjection;
    private (Vector3 Min, Vector3 Max)? _staticShadowBounds;
    private bool _sunShadowDirty = true;
    private bool _localShadowDirty = true;
    private int _localShadowColumns, _localShadowTileSize;
    private MapLight[] _shadowLights = [];
    private MapEntity[] _lightOwners = [];
    private Vector3[] _lightDirections = [];
    private Buffer* _lightsBuffer;
    private readonly List<nint> _localShadowFrameGroups = [];
    private int _lightCount;
    private TextureView* _depthView;
    private TextureView* _filmView;
    private PixelSize _depthSize;
    private readonly Dictionary<(string Name, nint Pipeline, int Lightmap, byte Primary),
        (nint Group, GpuResources Resources)> _materialGroups = [];
    private readonly HashSet<string> _shadowAlphaTextures = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Name, nint Pipeline), nint> _skyGroups = [];
    private readonly List<SceneDraw> _draws = [];
    private readonly SceneDrawOrder _order = new();
    private IReadOnlyList<SceneDraw> _cameraDraws = [];
    private readonly Dictionary<string, MaterialSource?> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SceneTerrainBlend> _terrainBlends = new(StringComparer.Ordinal);
    private RecoveredMapLighting? _recoveredLighting;
    private readonly SceneGeometry.Workspace _workspace = new();
    private readonly SceneGeometry.BrushMeshCache _brushCache = new();
    private readonly SceneGeometry.TerrainMeshCache _terrainCache = new();
    private bool _sceneDirty = true, _texturesDirty;
    private CompiledBspPreview? _compiledPreview;
    private IReadOnlyDictionary<MapEntity, Matrix4x4>? _physicsTransforms;
    private readonly List<(MapEntity Owner, nint Buffer, Matrix4x4 Model, Vector3[] ShadowPositions)> _physicsDraws = [];
    private IReadOnlyList<(MapEntity Entity, XModelSource Model)> _foliagePreview = [];
    private readonly Dictionary<XModelSource, PreparedPreviewModelMesh> _preparedModels =
        new(ReferenceEqualityComparer.Instance);
    private TaskCompletionSource<string?>? _destructiblePreparation;
    private IReadOnlyList<string> _destructibleMaterials = [];
    private string? _destructibleNotice;
    private string? _sceneSkyMaterial;
    private string? _compiledProbeNotice;
    private readonly Dictionary<string, SceneWaterSpectrum> _waves = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeWater = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _waterErrors = new(StringComparer.Ordinal);
    private readonly List<GfxReflectionProbe> _probes = [];
    private SceneReflections? _reflections;
    private bool _reflectionsDirty;
    private readonly SceneUnderwater _underwater = new();
    private readonly Stopwatch _waterClock = Stopwatch.StartNew();
    private WalkPlayerPreview? _walkPlayer;
    private WalkPlayerBuffers? _walkBuffers;
    private SceneFxBuffers? _fxBuffers;
    private FxSpritePreview? _fxPreview;
    private FxSpritePreview? _fxOutgoingPreview;
    private readonly Stopwatch _fxTransitionClock = new();
    private bool _fxPreviewOutlinesMarkers;
    private string? _fxPreviewNotice;
    private readonly List<(FxSpritePreview Preview, MapEntity Owner, Vector3 Origin, Matrix4x4 Orientation)> _mapFxPreviews = [];
    private readonly Dictionary<MapEntity, (string Name, FxSpritePreview Preview)> _mapFxInstances =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (FxSpritePreview? Preview, string? Notice)> _mapFxAssets =
        new(StringComparer.OrdinalIgnoreCase);
    private string? _mapFxAssetRoot, _mapFxPreviewNotice, _mapFxSourceNotice;
    private bool _mapFxPaused;
    private IReadOnlyList<string> _preparedFxMaterials = [];

    internal event EventHandler? StatusChanged;
    internal string? Error { get; private set; } = "Camera is waiting for WebGPU.";
    internal bool HasRenderingError { get; private set; }
    internal bool HasVisibleAnimatedWater => _waves.Count != 0;
    internal bool HasPendingTextures => _textures?.HasPendingTextures == true || _destructiblePreparation is not null;
    internal bool HasActiveFxPreview => _fxPreview is not null;
    internal bool HasPlayingFxPreview => _fxPreview?.IsPlaying == true || _fxTransitionClock.IsRunning;
    internal bool IsFxPreviewPaused => _fxPreview?.IsPaused == true;
    internal bool IsFxPreviewFinished => _fxPreview?.IsFinished == true;
    internal bool IsFxPreviewLooping => _fxPreview?.IsLooping == true;
    internal bool IsFxPreviewRepeating => _fxPreview?.Repeat == true;
    internal string? FxPreviewNotice => _fxPreviewNotice;
    internal (Vector3 Min, Vector3 Max)? FxPreviewBounds => _fxPreview?.PreviewBounds;
    internal bool HasActiveMapFxPreview => _mapFxPreviews.Count != 0;
    internal bool HasPlayingMapFxPreview => _mapFxPreviews.Any(item => item.Preview.IsPlaying);
    internal bool IsMapFxPreviewPaused => HasActiveMapFxPreview && _mapFxPaused;
    internal bool IsMapFxPreviewFinished => HasActiveMapFxPreview &&
        _mapFxPreviews.All(item => item.Preview.IsFinished);
    internal string? MapFxPreviewNotice => _mapFxPreviewNotice;
    internal LeakPath? LeakPath { get; set; }
    internal int LeakPointIndex { get; set; }
    internal bool PreviewLighting
    {
        get;
        set { if (field != value) { field = value; _sceneDirty = true; } }
    }
    internal bool PreviewMaterialShaders
    {
        get;
        set { if (field != value) { field = value; _sceneDirty = true; } }
    }
    internal bool PreviewWater
    {
        get;
        set { if (field != value) { field = value; _sceneDirty = true; } }
    }
    internal CameraMaterialMode MaterialMode
    {
        get;
        set { if (field != value) { field = value; _texturesDirty = _sceneDirty = true; } }
    }
    internal CompiledBspPreview? CompiledPreview
    {
        get => _compiledPreview;
        set { _compiledPreview = value; _texturesDirty = _sceneDirty = true; }
    }

    internal void Initialize()
    {
        try
        {
            _gpu = new GpuDevice();
            _preview = new GpuPreviewTarget(_gpu);
            _permanent = new GpuResources(_gpu);
            _sceneResources = new GpuResources(_gpu);
            _vertexBuffers = new SceneVertexBuffers(_gpu);
            _targets = new GpuResources(_gpu);
            _bindings = new GpuResources(_gpu);
            _textures = new SceneMaterialTextures(_gpu);
            _compiledLightmaps = new SceneCompiledLightmaps(_gpu);
            _film = new SceneFilmPreview(_gpu);
            _reflections = new SceneReflections(_gpu);
            _pipelines = new ScenePipelines(_gpu, _permanent);
            _sunPipeline = _pipelines.Sun;
            _localShadowPipeline = _pipelines.Local;
            _frameBuffer = _permanent.Buffer((ulong)sizeof(FrameUniform), BufferUsage.Uniform);
            _sunFrameGroup = _permanent.Bind(_sunPipeline, 0,
                [new BindGroupEntry { Binding = 0, Buffer = _frameBuffer,
                    Size = (ulong)sizeof(FrameUniform) }]);
            _sunShadowView = _permanent.View(_permanent.Image(2048, 2048, TextureFormat.Depth24Plus, 1,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding), aspect: TextureAspect.DepthOnly);
            _sunShadowSampler = _permanent.LinearSampler(compare: CompareFunction.LessEqual);
            _sceneDirty = true;
            PublishStatus(null);
        }
        catch (Exception exception) when (IsRenderException(exception))
        {
            ReleaseResources();
            PublishStatus($"WebGPU initialization: {exception.Message}", true);
        }
    }

    internal void Render(PixelSize size, Matrix4x4 viewProjection, Vector3 eye,
        EditorSession session, Func<string, MaterialSource?>? resolveMaterial,
        FilmPreview filmPreview, FogPreview fogPreview, bool showWalkPlayer, double walkPlayerSeconds,
        Vector3 walkForward, float horizontalMotionAmount, bool running)
    {
        if (_gpu is null || _preview is null || _textures is null || _pipelines is null ||
            _preview.Pending || size.Width < 1 || size.Height < 1)
            return;
        try
        {
            if (!ReferenceEquals(_recoveredLighting, session.RecoveredLighting))
            {
                _recoveredLighting = session.RecoveredLighting;
                _texturesDirty = _sceneDirty = true;
            }
            if (_texturesDirty)
            {
                ClearBindings();
                ClearWaves();
                _textures.Reload();
                _texturesDirty = false;
            }
            _reflectionsDirty |= _sceneDirty;
            if (_sceneDirty) BuildScene(session, resolveMaterial);
            SceneDrawOrder? effects = UpdateEffects(_gpu, _pipelines, eye, resolveMaterial);
            WalkPlayerBuffers? player = null;
            if (showWalkPlayer && _walkPlayer is { } preview)
            {
                if (_walkBuffers is null)
                {
                    _walkBuffers = new WalkPlayerBuffers(_gpu, preview);
                    _walkBuffers.Prepare(this, _pipelines, _textures);
                }
                player = _walkBuffers;
                player.Update(eye, walkForward, walkPlayerSeconds, horizontalMotionAmount, running);
            }
            bool posesChanged = UpdatePhysicsDraws(_gpu);
            _cameraDraws = _order.ForCamera(eye, viewProjection, _physicsTransforms, posesChanged, effects);
            UpdateLightSweep(session);
            if (_textures.UploadReady() is { Count: > 0 } uploaded)
            {
                InvalidateMaterialGroups(uploaded);
                _reflectionsDirty = true;
                if (_shadowAlphaTextures.Overlaps(uploaded))
                    _sunShadowDirty = _localShadowDirty = true;
            }
            if (_destructiblePreparation is not null)
            {
                foreach (string material in _destructibleMaterials)
                    _textures.Get(material, resolveMaterial);
                if (_destructibleMaterials.All(_textures.IsReady))
                {
                    _destructiblePreparation.TrySetResult(_destructibleNotice);
                    _destructiblePreparation = null;
                    _destructibleMaterials = [];
                }
            }
            foreach (string material in _preparedFxMaterials)
                _textures.Get(material, resolveMaterial);
            var sun = MapSunProperties.TryRead(session.Scene.Document.World, out MapSunProperties? value, out _)
                ? value : null;
            Vector3 sunDirection = sun?.Direction ?? new Vector3(0.3f, 0.4f, -1);
            Vector3 sunColor = sun is { } sourceSun ? sourceSun.Color * sourceSun.Intensity : Vector3.Zero;
            if (_compiledPreview is { DirectionalSuns.Count: > 0 } compiledSun)
            {
                var (_, directional) = compiledSun.DirectionalSuns.First();
                sunDirection = directional.Direction;
                sunColor = directional.ColorLinear;
            }
            var shadowBounds = _compiledPreview is null && PreviewLighting && sun is not null
                ? ShadowBounds() : null;
            bool sunShadow = shadowBounds.HasValue;
            Matrix4x4 sunMatrix = shadowBounds is { } bounds
                ? SunProjection(bounds, sunDirection)
                : Matrix4x4.Identity;
            if (sunMatrix != _sunViewProjection) _sunShadowDirty = true;
            _sunViewProjection = sunMatrix;
            var frame = new FrameUniform
            {
                ViewProjection = viewProjection,
                EyeFogStart = new Vector4(eye, fogPreview.StartDistance),
                FogColorDensity = new Vector4(fogPreview.Color, MathF.Log(2) / Math.Max(fogPreview.HalfDistance, 0.001f)),
                FogEnabledMaxSun = new Vector4(fogPreview.Enabled ? 1 : 0, fogPreview.MaxOpacity,
                    PreviewLighting || _compiledPreview is not null ? _lightCount : 0, sunShadow ? 1 : 0),
                SunDirection = new Vector4(sunDirection, 0),
                SunColor = new Vector4(sunColor, PreviewLighting || _compiledPreview is not null ? 1 : 0),
                SunViewProjection = sunMatrix,
                WaterTime = new Vector4((float)(_waterClock.Elapsed.TotalSeconds % 43200), 0, 0, 0),
                LocalShadowAtlas = new Vector4(_localShadowColumns,
                    Math.Max(1, (int)Math.Ceiling(_shadowLights.Length * 6d / _localShadowColumns)),
                    _localShadowTileSize, PreviewLighting && _shadowLights.Length != 0 ? 1 : 0),
                CubicClip = new Vector4(eye,
                    _compiledPreview is null && session.CubicClipEnabled ? session.CubicClipDistance : -1)
            };
            float simulationTime = frame.WaterTime.X;
            Vector4 underwater = _underwater.Update(eye, _waterClock.Elapsed.TotalSeconds);
            bool composite = !filmPreview.IsNeutral || underwater.W > 0;
            FrameUniform capture = frame;
            _gpu.Api.QueueWriteBuffer(_gpu.Queue, _frameBuffer, 0, &frame, (nuint)sizeof(FrameUniform));
            EnsureDepth(size);
            _preview.Render(size.Width, size.Height, (encoder, color, _, _) =>
            {
                if (PreviewLighting && _localShadowDirty && _shadowLights.Length != 0)
                {
                    DrawShadows(encoder, resolveMaterial, local: true);
                    _localShadowDirty = false;
                }
                if (sunShadow && _sunShadowDirty)
                {
                    DrawShadows(encoder, resolveMaterial, local: false);
                    _sunShadowDirty = false;
                }
                if (_reflectionsDirty && !session.DeferPreviewLighting && !_textures.HasPendingTextures)
                {
                    if (_reflections is { } reflections)
                    {
                        if (_probes.Count > 1) ClearBindings();
                        reflections.Capture(encoder, this, _frameBuffer, capture, _probes, _draws, resolveMaterial);
                    }
                    _reflectionsDirty = false;
                }
                foreach (var wave in _waves.Values)
                    wave.Update(encoder, simulationTime);
                DrawScene(encoder, composite ? _filmView : color, resolveMaterial, player: player);
                if (composite)
                    _film!.Draw(encoder, color, _filmView, size, filmPreview, underwater);
            });
            string? status = string.Join("\n", new[] { _textures.Error, _compiledProbeNotice, _waterErrors.Values.FirstOrDefault() }
                .Where(message => !string.IsNullOrWhiteSpace(message)));
            PublishStatus(status.Length == 0 ? null : status);
        }
        catch (Exception exception) when (IsRenderException(exception))
        {
            ReleaseResources();
            PublishStatus($"Camera rendering: {exception.Message}", true);
        }
    }

    internal bool TryReadFrame(Action<nint, int> copyRows)
    {
        if (_preview is not { Pending: true }) return true;
        try { return _preview.TryRead(copyRows); }
        catch (Exception exception) when (IsRenderException(exception))
        {
            ReleaseResources();
            PublishStatus($"Camera readback: {exception.Message}", true);
            return true;
        }
    }

    private bool UpdatePhysicsDraws(GpuDevice gpu)
    {
        if (_physicsTransforms is null) return false;
        bool changed = false;
        foreach (ref var draw in CollectionsMarshal.AsSpan(_physicsDraws))
        {
            Matrix4x4 model = _physicsTransforms.GetValueOrDefault(draw.Owner, Matrix4x4.Identity);
            if (model == draw.Model) continue;
            // Model is the first field of the draw uniform shared by camera and shadow passes.
            gpu.Api.QueueWriteBuffer(gpu.Queue, (Buffer*)draw.Buffer, 0, &model, (nuint)sizeof(Matrix4x4));
            draw.Model = model;
            changed = true;
        }
        if (changed) _sunShadowDirty = _localShadowDirty = _reflectionsDirty = true;
        return changed;
    }

    private (Vector3 Min, Vector3 Max)? ShadowBounds()
    {
        var bounds = _staticShadowBounds;
        foreach (var draw in _physicsDraws)
            foreach (var position in draw.ShadowPositions)
                IncludePosition(ref bounds, Vector3.Transform(position, draw.Model));
        return bounds;
    }

    private static void IncludePosition(ref (Vector3 Min, Vector3 Max)? bounds, Vector3 position)
    {
        bounds = bounds is { } current
            ? (Vector3.Min(current.Min, position), Vector3.Max(current.Max, position))
            : (position, position);
    }

    private void UpdateLightSweep(EditorSession session)
    {
        if (_gpu is null || _lightsBuffer == null || _compiledPreview is not null) return;
        for (int index = 0; index < _shadowLights.Length; index++)
        {
            MapLight light = _shadowLights[index];
            Vector3 direction = ReferenceEquals(_lightOwners[index], session.LightSweepPreviewEntity) &&
                light.IsMoving
                ? light.DirectionAt(session.LightSweepPreviewSeconds + MapLight.SweepWarmupSeconds)
                : light.Direction;
            if (_lightDirections[index] == direction) continue;
            _lightDirections[index] = direction;
            bool primarySpot = light.IsPrimary && light.IsSpotlight;
            Vector4 value = new(direction, primarySpot ? MathF.Cos(light.OuterAngle) : light.OuterAngle);
            ulong offset = checked((ulong)(index * sizeof(PreviewLight) + 2 * sizeof(Vector4)));
            _gpu.Api.QueueWriteBuffer(_gpu.Queue, _lightsBuffer, offset, &value, (nuint)sizeof(Vector4));
        }
    }

    private void EnsureDepth(PixelSize size)
    {
        if (size == _depthSize) return;
        _targets!.Dispose();
        _depthView = _targets.View(_targets.Image(size.Width, size.Height, GpuPipeline.DepthFormat, 1,
            TextureUsage.RenderAttachment));
        _filmView = _targets.View(_targets.Image(size.Width, size.Height, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding));
        _depthSize = size;
    }

    internal void DrawScene(CommandEncoder* encoder, TextureView* colorView,
        Func<string, MaterialSource?>? resolveMaterial, TextureView* probeDepth = null, WalkPlayerBuffers? player = null)
    {
        GpuDevice gpu = _gpu!;
        var color = new RenderPassColorAttachment
        {
            View = colorView,
            DepthSlice = WebGPU.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new Color(0.075, 0.09, 0.11, 1)
        };
        var depth = new RenderPassDepthStencilAttachment
        {
            View = probeDepth == null ? _depthView : probeDepth,
            DepthLoadOp = LoadOp.Clear,
            DepthStoreOp = StoreOp.Store,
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
        RenderPassEncoder* pass = gpu.Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
        try
        {
            int boundPage = -1;
            bool effectsBound = false;
            // A probe sees all six directions, including geometry behind the camera.
            foreach (SceneDraw draw in probeDepth == null ? _cameraDraws : _draws)
            {
                if (draw.Count <= 0 || probeDepth != null && !draw.Reflect) continue;
                BindDraw(draw);
                if (draw.IsEffect)
                {
                    if (!effectsBound)
                    {
                        var effects = _fxBuffers ?? throw new InvalidOperationException("FX buffers are unavailable.");
                        effects.Bind(pass);
                        effectsBound = true;
                        boundPage = -1;
                    }
                    gpu.Api.RenderPassEncoderDraw(pass, (uint)draw.Count, 1, (uint)draw.Start, 0);
                }
                else
                {
                    VertexBuffers.Draw(gpu.Api, pass, draw, ref boundPage);
                    effectsBound = false;
                }
            }
            if (player is not null)
            {
                player.Bind(pass);
                foreach (var draw in player.Draws)
                {
                    BindDraw(draw);
                    gpu.Api.RenderPassEncoderDraw(pass, (uint)draw.Count, 1, (uint)draw.Start, 0);
                }
            }

            void BindDraw(in SceneDraw draw)
            {
                var pipeline = (RenderPipeline*)draw.Pipeline;
                gpu.Api.RenderPassEncoderSetPipeline(pass, pipeline);
                gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, (BindGroup*)draw.Frame, 0, null);
                gpu.Api.RenderPassEncoderSetBindGroup(pass, 1, MaterialGroup(draw.Sky ? "" : draw.Material,
                    resolveMaterial, pipeline, draw.LightmapIndex, draw.PrimaryLightIndex), 0, null);
                gpu.Api.RenderPassEncoderSetBindGroup(pass, 2, (BindGroup*)draw.Constants, 0, null);
                string sky = draw.Sky ? draw.Material : draw.Water ? _sceneSkyMaterial ?? "" : "";
                gpu.Api.RenderPassEncoderSetBindGroup(pass, 3,
                    SkyGroup(sky, draw.Water || _recoveredLighting is not null ? draw.ReflectionProbeIndex : (byte)0,
                        pipeline, draw.Water), 0, null);
            }
        }
        finally
        {
            gpu.Api.RenderPassEncoderEnd(pass);
            gpu.Api.RenderPassEncoderRelease(pass);
        }
        gpu.Check();
    }

    private void DrawShadows(CommandEncoder* encoder, Func<string, MaterialSource?>? resolveMaterial, bool local)
    {
        GpuDevice gpu = _gpu ?? throw new InvalidOperationException("WebGPU device is unavailable.");
        var pipeline = local ? _localShadowPipeline : _sunPipeline;
        var depth = new RenderPassDepthStencilAttachment
        {
            View = local ? _localShadowView : _sunShadowView,
            DepthLoadOp = LoadOp.Clear,
            DepthStoreOp = StoreOp.Store,
            DepthClearValue = 1
        };
        var descriptor = new RenderPassDescriptor { DepthStencilAttachment = &depth };
        RenderPassEncoder* pass = gpu.Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
        try
        {
            gpu.Api.RenderPassEncoderSetPipeline(pass, pipeline);
            int boundPage = -1;
            int faces = local ? _localShadowFrameGroups.Count : 1;
            for (int face = 0; face < faces; face++)
            {
                var group = _sunFrameGroup;
                if (local)
                {
                    uint x = (uint)((face % _localShadowColumns) * _localShadowTileSize);
                    uint y = (uint)((face / _localShadowColumns) * _localShadowTileSize);
                    uint tile = (uint)_localShadowTileSize;
                    gpu.Api.RenderPassEncoderSetViewport(pass, x, y, tile, tile, 0, 1);
                    gpu.Api.RenderPassEncoderSetScissorRect(pass, x, y, tile, tile);
                    group = (BindGroup*)_localShadowFrameGroups[face];
                }
                gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, group, 0, null);
                foreach (SceneDraw draw in _draws)
                {
                    if (!draw.CastsShadow) continue;
                    string shadowMaterial = _shadowAlphaTextures.Contains(draw.Material) ? draw.Material : "";
                    gpu.Api.RenderPassEncoderSetBindGroup(pass, 1,
                        MaterialGroup(shadowMaterial, resolveMaterial, pipeline, CompiledBspPreview.NoLightmap, 0), 0, null);
                    var constants = local ? draw.LocalConstants : draw.SunConstants;
                    gpu.Api.RenderPassEncoderSetBindGroup(pass, 2, (BindGroup*)constants, 0, null);
                    VertexBuffers.Draw(gpu.Api, pass, draw, ref boundPage);
                }
            }
        }
        finally
        {
            gpu.Api.RenderPassEncoderEnd(pass);
            gpu.Api.RenderPassEncoderRelease(pass);
        }
        gpu.Check();
    }

    private BindGroup* MaterialGroup(string name, Func<string, MaterialSource?>? resolve, RenderPipeline* pipeline,
        int lightmapIndex, byte primaryLightIndex)
    {
        var key = (name, (nint)pipeline, lightmapIndex, primaryLightIndex);
        if (_materialGroups.TryGetValue(key, out var cached)) return (BindGroup*)cached.Group;
        TextureView* fallback = _textures!.Neutral();
        _waves.TryGetValue(name, out var wave);
        _sources.TryGetValue(name, out var source);
        var layers = PreviewMaterialShaders && wave is null ? source : null;
        var detail = layers?.NormalMap is null ? null : layers.DetailMap;
        var sampler = _textures.SamplerFor(source);
        _terrainBlends.TryGetValue(name, out var blend);
        TextureView* view = name.Length == 0 || wave is not null ? fallback : _textures.Get(blend?.Base.Name ?? name, Resolve);
        MaterialSource? Resolve(string key) => source ?? resolve?.Invoke(key);
        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[25];
        entries[0] = new BindGroupEntry { Binding = 0, TextureView = view };
        entries[1] = new BindGroupEntry { Binding = 1, Sampler = sampler };
        int count = 2;
        if (pipeline != _sunPipeline && pipeline != _localShadowPipeline)
        {
            entries[count++] = new BindGroupEntry { Binding = 2, TextureView = _compiledLightmaps!.Diffuse(lightmapIndex) };
            entries[count++] = new BindGroupEntry { Binding = 3, TextureView = _compiledLightmaps.SunVisibility(lightmapIndex, primaryLightIndex) };
            entries[count++] = new BindGroupEntry { Binding = 4, Sampler = _compiledLightmaps.Sampler };
            if (blend is null)
            {
                entries[count++] = new BindGroupEntry { Binding = 5, TextureView = wave is null ? fallback : wave.Height };
                entries[count++] = new BindGroupEntry { Binding = 6, Sampler = wave is null ? _textures.Sampler : wave.Sampler };
                entries[count++] = new BindGroupEntry { Binding = 7, TextureView = wave is null || wave.Foam == null ? _textures.Layer(null) : wave.Foam };
            }
            entries[count++] = new BindGroupEntry { Binding = 8, TextureView = _textures.Layer(layers?.NormalMap, normal: true) };
            entries[count++] = new BindGroupEntry { Binding = 9, TextureView = _textures.Layer(detail, normal: true) };
            entries[count++] = new BindGroupEntry { Binding = 10, TextureView = _textures.Layer(layers?.SpecularMap) };
            entries[count++] = new BindGroupEntry { Binding = 11, Sampler = _textures.SamplerFor(layers?.NormalMap) };
            entries[count++] = new BindGroupEntry { Binding = 12, Sampler = _textures.SamplerFor(detail) };
            entries[count++] = new BindGroupEntry { Binding = 13, Sampler = _textures.SamplerFor(layers?.SpecularMap) };
            if (blend is not null)
            {
                blend.Bind(entries[count..], _textures, PreviewMaterialShaders);
                count = entries.Length;
            }
        }
        var resources = new GpuResources(_gpu ?? throw new InvalidOperationException("WebGPU device is unavailable."));
        try
        {
            BindGroup* binding = resources.Bind(pipeline, 1, entries[..count]);
            _materialGroups.Add(key, ((nint)binding, resources));
            return binding;
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    private BindGroup* SkyGroup(string name, byte probe, RenderPipeline* pipeline, bool water)
    {
        bool baked = probe > 0 && (_compiledPreview is not null || !water);
        string keyName = probe > 0 ? (baked ? "\0probe:" : "\0water:") + probe : name;
        var key = (keyName, (nint)pipeline);
        if (_skyGroups.TryGetValue(key, out nint group)) return (BindGroup*)group;
        TextureView* view = null;
        if (probe > 0 && !baked && _reflections is not null)
            view = _reflections.View(probe);
        if (view == null)
        {
            string cube = baked ? keyName : name;
            view = _textures!.Cube(cube, _sources.GetValueOrDefault(cube));
        }
        BindGroup* binding = _bindings!.Bind(pipeline, 3,
        [
            new BindGroupEntry { Binding = 0, TextureView = view },
            new BindGroupEntry { Binding = 1, Sampler = baked ? _compiledLightmaps!.ProbeSampler : _textures!.Sampler }
        ]);
        _skyGroups[key] = (nint)binding;
        return binding;
    }

    internal nint FrameGroup(RenderPipeline* pipeline)
    {
        if (_frameGroups.TryGetValue((nint)pipeline, out nint group)) return group;
        var resources = _sceneResources ?? throw new InvalidOperationException("The camera scene is unavailable.");
        group = (nint)resources.Bind(pipeline, 0,
        [
            new BindGroupEntry { Buffer = _frameBuffer, Size = (ulong)sizeof(FrameUniform) },
            new BindGroupEntry { Binding = 1, Buffer = _lightsBuffer,
                Size = (ulong)Math.Max(1, _lightCount) * (ulong)sizeof(PreviewLight) },
            new BindGroupEntry { Binding = 2, TextureView = _sunShadowView },
            new BindGroupEntry { Binding = 3, Sampler = _sunShadowSampler },
            new BindGroupEntry { Binding = 4, TextureView = _localShadowView }
        ]);
        _frameGroups[(nint)pipeline] = group;
        return group;
    }

    private MaterialSource? ResolveSource(string name, Func<string, MaterialSource?>? resolveMaterial)
    {
        if (_sources.TryGetValue(name, out var cached)) return cached;
        MaterialSource? source = resolveMaterial?.Invoke(name);
        if (MaterialMode == CameraMaterialMode.Game) source = source?.GameMaterial ?? source;
        _sources.Add(name, source);
        return source;
    }

    private void BuildScene(EditorSession session, Func<string, MaterialSource?>? resolveMaterial)
    {
        ClearBindings();
        ReleaseWalkBuffers();
        ReleaseFxBuffers();
        _sceneResources!.Dispose();
        _activeWater.Clear();
        _probes.Clear();
        _draws.Clear();
        _physicsDraws.Clear();
        _order.Clear();
        _sources.Clear();
        _terrainBlends.Clear();
        _shadowAlphaTextures.Clear();
        _sunShadowDirty = true;
        _localShadowDirty = true;
        _sceneSkyMaterial = null;
        _compiledProbeNotice = null;
        var recovered = _compiledPreview is null && PreviewLighting ? _recoveredLighting : null;
        var lighting = _compiledPreview ?? recovered?.Preview;
        _compiledLightmaps!.Load(lighting);
        var previewLights = new List<PreviewLight>();
        var shadowLights = new List<MapLight>();
        var lightOwners = new List<MapEntity>();
        if (_compiledPreview is { } lightmap)
        {
            foreach (var (_, local) in lightmap.PrimaryLocalLights)
                previewLights.Add(new PreviewLight
                {
                    PositionRadius = new Vector4(local.Origin, local.Radius),
                    ColorExponent = new Vector4(local.ColorLinear, local.Exponent),
                    DirectionOuter = new Vector4(local.Direction, local.OuterCos),
                    InnerSpotPrimary = new Vector4(local.InnerCos, local.IsSpotlight ? 1 : 0, 1, 0)
                });
        }
        else if (PreviewLighting)
        {
            foreach (MapEntity entity in session.Scene.Document.Entities)
            {
                if (entity.ClassName != "light" ||
                    !MapLight.TryCreate(entity, session.Scene.ResolveTargets(entity), out MapLight light, out _))
                    continue;
                shadowLights.Add(light);
                lightOwners.Add(session.Scene.Owner(entity) as MapEntity ?? entity);
                bool primarySpot = light.IsPrimary && light.IsSpotlight;
                previewLights.Add(new PreviewLight
                {
                    PositionRadius = new Vector4(light.Origin, light.Radius),
                    ColorExponent = new Vector4(light.Color, light.Exponent),
                    DirectionOuter = new Vector4(light.Direction,
                        primarySpot ? MathF.Cos(light.OuterAngle) : light.OuterAngle),
                    InnerSpotPrimary = new Vector4(
                        primarySpot ? MathF.Cos(light.InnerAngle) : light.InnerAngle,
                        light.IsSpotlight ? 1 : 0, light.IsPrimary ? 1 : 0, 0)
                });
            }
        }
        _lightCount = previewLights.Count;
        _shadowLights = shadowLights.ToArray();
        _lightOwners = lightOwners.ToArray();
        _lightDirections = _shadowLights.Select(light => light.Direction).ToArray();
        int faceCount = _shadowLights.Length * 6;
        _localShadowColumns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(faceCount)));
        int rows = Math.Max(1, (faceCount + _localShadowColumns - 1) / _localShadowColumns);
        _localShadowTileSize = faceCount == 0 ? 1 : Math.Min(256, 4096 / Math.Max(rows, _localShadowColumns));
        if (_localShadowTileSize < 2 && faceCount != 0)
            throw new NotSupportedException("The local-light shadow atlas exceeds the WebGPU texture limit.");
        _localShadowView = _sceneResources.View(_sceneResources.Image(
            _localShadowColumns * _localShadowTileSize, rows * _localShadowTileSize,
            TextureFormat.Depth24Plus, 1, TextureUsage.RenderAttachment | TextureUsage.TextureBinding),
            aspect: TextureAspect.DepthOnly);
        _localShadowFrameGroups.Clear();
        foreach (MapLight light in _shadowLights)
        for (int face = 0; face < 6; face++)
        {
            float near = Math.Max(float.Epsilon, Math.Min(0.01f, light.Radius * 0.001f));
            float far = Math.Max(near * 2, light.Radius);
            var local = new LocalShadowFrame
            {
                ViewProjection = SceneReflections.CubeView(light.Origin, face) *
                    Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, near, far),
                PositionRadius = new Vector4(light.Origin, light.Radius)
            };
            Buffer* localBuffer = _sceneResources.Buffer((ulong)sizeof(LocalShadowFrame), BufferUsage.Uniform, &local);
            _localShadowFrameGroups.Add((nint)_sceneResources.Bind(_localShadowPipeline, 0,
                [new BindGroupEntry { Binding = 5, Buffer = localBuffer,
                    Size = (ulong)sizeof(LocalShadowFrame) }]));
        }
        PreviewLight[] lightData = previewLights.Count == 0 ? new PreviewLight[1] : previewLights.ToArray();
        fixed (PreviewLight* pointer = lightData)
        {
            Buffer* lightBuffer = _sceneResources.Buffer((ulong)lightData.Length * (ulong)sizeof(PreviewLight),
                BufferUsage.Storage, pointer);
            _lightsBuffer = lightBuffer;
        }
        _frameGroups.Clear();
        var pipelines = _pipelines ?? throw new InvalidOperationException("The scene pipelines are unavailable.");
        RenderState previousState = RenderState.Default;

        MaterialSource? Resolve(string name) => ResolveSource(name, resolveMaterial);

        SceneVertex[] vertices;
        int count;
        SceneVertex[]? reusableVertices = null;
        Vector2[] lightmapUvs = [];
        var additionalVertices = new List<SceneVertex>();
        if (lighting is not null)
        {
            for (int probe = 1; probe < lighting.ReflectionProbeRgbaMips.Count; probe++)
            {
                if (lighting.ReflectionProbeRgbaMips[probe] is not { Count: > 0 } mips) continue;
                try
                {
                    _textures!.UploadCube("\0probe:" + probe, GfxReflectionProbeCodec.ReflectionProbeEdgeLength,
                        mips);
                }
                catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                {
                    _compiledProbeNotice ??= $"Could not load reflection probe {probe}. {exception.Message}";
                }
            }
        }
        if (_compiledPreview is { } compiled)
        {
            vertices = compiled.Vertices;
            count = vertices.Length;
            foreach (var batch in compiled.Batches)
                AddBatch(batch.Material, batch.Start, batch.Count, batch.WireStart, batch.WireCount, null);
            foreach (var (_, transform, model) in compiled.Models)
                AddModel(model, transform);
        }
        else
        {
            var geometry = new SceneGeometry(session.Scene, session.TransformMode, session.Tool, Resolve,
                LeakPath, LeakPointIndex, _fxPreviewOutlinesMarkers || _mapFxPreviews.Count != 0,
                PreviewWater, _workspace, _brushCache, _terrainCache, materialMode: MaterialMode,
                blendTerrain: session.AlphaPreviewEnabled);
            vertices = geometry.Vertices;
            count = geometry.VertexCount;
            reusableVertices = vertices;
            if (recovered is not null) lightmapUvs = new Vector2[count];
            foreach (var (key, blend) in geometry.TerrainBlends)
            {
                _terrainBlends.Add(key, blend);
                _sources.Add(key, blend.Base);
            }
            if (PreviewWater && geometry.Batches.Any(batch => Resolve(batch.Material)?.IsWater == true))
            {
                _probes.Add(new GfxReflectionProbe(0, 0, 0));
                foreach (var entity in session.Scene.Document.Entities)
                {
                    if (entity.ClassName != "reflection_probe" || !entity.TryGetOrigin(out Vector3 origin)) continue;
                    if (_probes.Count > 67)
                    {
                        _compiledProbeNotice = "Water preview supports up to 67 authored reflection probes.";
                        break;
                    }
                    _probes.Add(new GfxReflectionProbe(origin.X, origin.Y, origin.Z));
                }
            }
            foreach (var batch in geometry.Batches)
            {
                if (recovered is not null && batch.Count > 0 &&
                    Resolve(batch.Material) is { IsSky: false, IsWater: false, Surface.IsBlended: false } world &&
                    world.TechniqueSetBasename.StartsWith('w'))
                {
                    foreach (var range in recovered.GroupTriangles(vertices, lightmapUvs, batch.Start, batch.Count))
                        AddBatch(batch.Material, range.Start, range.Count, 0, 0, null, range.Probe,
                            sourceLightmap: range.Lightmap, sourcePrimary: range.Primary);
                    if (MaterialMode == CameraMaterialMode.Outlines) AddLines(batch.WireStart, batch.WireCount);
                    continue;
                }
                if (_probes.Count <= 1 || Resolve(batch.Material)?.IsWater != true)
                {
                    AddBatch(batch.Material, batch.Start, batch.Count, batch.WireStart, batch.WireCount, null);
                    continue;
                }
                foreach (var (start, length, probe) in SceneReflections.Ranges(geometry, batch.Start, batch.Count, _probes))
                    AddBatch(batch.Material, start, length, 0, 0, null, probe);
                if (MaterialMode == CameraMaterialMode.Outlines) AddLines(batch.WireStart, batch.WireCount);
            }
            foreach (var batch in geometry.PhysicsBatches)
                AddBatch(batch.Material, batch.Start, batch.Count, batch.WireStart, batch.WireCount, batch.Owner);
            if (!session.IsRecoveredMap || MaterialMode != CameraMaterialMode.Game)
                AddLines(geometry.GridStart, geometry.GridCount);
            AddLines(geometry.HighlightStart, geometry.HighlightCount);
            AddLines(geometry.OutlineStart, geometry.OutlineCount);
            AddLines(geometry.AxesStart, geometry.AxesCount);
            AddLines(geometry.LeakPathStart, geometry.LeakPathCount);
            AddLines(geometry.GlyphStart, geometry.GlyphCount);
            foreach (var line in geometry.PhysicsOutlines)
                AddLines(line.Start, line.Count, line.Owner);
            foreach (var (entity, model) in _foliagePreview)
                AddModel(model, XModelGeometry.Transform(entity));
            if (session.Scene.DestructiblePreviewEntity is { } destructible &&
                session.Scene.DestructiblePreviewModel is { } previewModel)
                AddModel(previewModel, XModelGeometry.Transform(destructible));
        }
        if (additionalVertices.Count != 0)
        {
            var combined = new SceneVertex[count + additionalVertices.Count];
            Array.Copy(vertices, combined, count);
            additionalVertices.CopyTo(combined, count);
            vertices = combined;
            count = combined.Length;
        }
        _staticShadowBounds = null;
        foreach (SceneDraw draw in _draws)
        {
            if (!draw.CastsShadow || draw.Owner is not null) continue;
            for (int index = draw.Start; index < draw.Start + draw.Count; index++)
                IncludePosition(ref _staticShadowBounds, vertices[index].Position);
        }
        if (_compiledPreview is { } previewWithUvs) lightmapUvs = previewWithUvs.LightmapUvs;
        if (lightmapUvs.Length < count) Array.Resize(ref lightmapUvs, count);
        VertexBuffers.Upload(_sceneResources, vertices.AsSpan(0, count), lightmapUvs);
        if (reusableVertices is not null)
            _workspace.Release(reusableVertices, count);
        _sceneDirty = false;
        foreach (string name in _waves.Keys.Where(name => !_activeWater.Contains(name)).ToArray())
        {
            _waves[name].Dispose();
            _waves.Remove(name);
        }
        foreach (string name in _waterErrors.Keys.Where(name => !_activeWater.Contains(name)).ToArray())
            _waterErrors.Remove(name);
        _underwater.SetVolumes(HasVisibleAnimatedWater && _compiledPreview is null
            ? session.Scene.Document.World.Brushes : [], Resolve);

        void AddBatch(string material, int start, int triangles, int wireStart, int wires, MapEntity? owner,
            byte sourceProbe = 0, int sourceLightmap = CompiledBspPreview.NoLightmap,
            byte sourcePrimary = 0)
        {
            MaterialSource? source = Resolve(material);
            MaterialSurfaceState state = source?.Surface ?? MaterialSurfaceState.Opaque;
            bool water = PreviewWater && triangles > 0 && source is { IsWater: true } && PrepareWater(material, source);
            if (source?.IsWater == true)
            {
                state = state with
                {
                    BlendOperation = water ? GfxBlendOperation.Add : GfxBlendOperation.Disabled,
                    Source = water ? GfxBlend.SourceAlpha : GfxBlend.One,
                    Destination = water ? GfxBlend.InverseSourceAlpha : GfxBlend.Zero,
                    DepthWrite = true,
                    CullFace = GfxCullFace.None,
                    AlphaTest = null,
                    SortKey = (int)WaterMaterialAuthoring.SurfaceSortKey
                };
            }
            else if (!session.AlphaPreviewEnabled && state.IsBlended)
            {
                state = state with
                {
                    BlendOperation = GfxBlendOperation.Disabled, Source = GfxBlend.One,
                    Destination = GfxBlend.Zero, DepthWrite = true
                };
            }
            if (source?.IsSky == true) _sceneSkyMaterial ??= material;
            if (triangles > 0)
            {
                (int lightmapIndex, byte primaryIndex, byte reflectionProbe) = _compiledPreview is { } compiled &&
                    start < compiled.Vertices.Length
                    ? compiled.LightingAt(start)
                    : (sourceLightmap, sourcePrimary, sourceProbe);
                AddDraw(material, start, triangles, false, owner, state,
                    new Vector4(1,
                        source?.IsSky == true ? -1 : water ? 2 :
                            PreviewLighting || _compiledPreview is not null ? 1 : 0,
                        (float)state.AlphaTest.GetValueOrDefault(),
                        state.IgnoresVertexColor ? 1 : 0), source?.IsSky == true, water, source,
                    lightmapIndex, primaryIndex, reflectionProbe);
            }
            AddLines(wireStart, wires, owner);
        }

        void AddModel(XModelSource model, Matrix4x4 transform)
        {
            if (!Matrix4x4.Invert(transform, out Matrix4x4 inverse)) return;
            Matrix4x4 normalTransform = Matrix4x4.Transpose(inverse);
            bool mirrored = transform.GetDeterminant() < 0;
            if (!_preparedModels.TryGetValue(model, out var mesh))
                mesh = PreparedPreviewModelMesh.Build(model);
            foreach (var (material, offset, length) in mesh.Batches)
            {
                if (_compiledPreview is null && MaterialMode != CameraMaterialMode.Authoring &&
                    MaterialSource.IsEditorOnlyMaterial(material, Resolve(material))) continue;
                int start = count + additionalVertices.Count;
                for (int index = offset; index < offset + length; index += 3)
                {
                    additionalVertices.Add(mesh.Vertices[index].Transform(transform, normalTransform));
                    additionalVertices.Add(mesh.Vertices[index + (mirrored ? 2 : 1)].Transform(transform, normalTransform));
                    additionalVertices.Add(mesh.Vertices[index + (mirrored ? 1 : 2)].Transform(transform, normalTransform));
                }
                AddBatch(material, start, length, 0, 0, null);
            }
        }

        void AddLines(int start, int lines, MapEntity? owner = null)
        {
            if (lines <= 0) return;
            AddDraw("", start, lines, true, owner, MaterialSurfaceState.Opaque, Vector4.Zero);
        }

        void AddDraw(string material, int start, int length, bool lines, MapEntity? owner,
            MaterialSurfaceState state, Vector4 flags, bool sky = false,
            bool water = false, MaterialSource? source = null,
            int lightmapIndex = CompiledBspPreview.NoLightmap, byte primaryIndex = 0,
            byte reflectionProbe = 0)
        {
            var data = new DrawUniform(state, flags, source, PreviewMaterialShaders && !water && !sky);
            if (owner is not null && _physicsTransforms?.TryGetValue(owner, out var pose) == true)
                data.Model = pose;
            if (water && source is not null)
            {
                (data.WaterShape, data.WaterMotion) = source.Ocean?.GetParameters() ??
                    (Vector4.Zero, new Vector4(0, 1, 1, 0));
                data.Material.Z = _compiledPreview is null && reflectionProbe != 0 ? 1 : 0;
                data.WaterColor = source.WaterColor;
                data.Environment = source.EnvMapParms;
            }
            bool terrain = _terrainBlends.TryGetValue(material, out var blend);
            if (blend is not null) blend.SetUniforms(ref data, PreviewMaterialShaders);
            if (lighting is not null)
            {
                int mode = _compiledLightmaps!.Mode(lightmapIndex, primaryIndex);
                data.Compiled = new Vector4(mode, 0, 0, lighting.HasNativeLightmaps && mode is 1 or 3 ? 1 : 0);
                if (data.Compiled.W != 0 && reflectionProbe > 0 && reflectionProbe < lighting.ReflectionProbeRgbaMips.Count &&
                    lighting.ReflectionProbeRgbaMips[reflectionProbe] is { Count: > 0 }) data.Material.Z = 1;
                if (mode == 3 && lighting.DirectionalSuns.TryGetValue(primaryIndex, out var sun))
                {
                    data.Compiled.Y = 1;
                    data.CompiledSunDirection = new Vector4(sun.Direction, 0);
                    data.CompiledSunColor = new Vector4(sun.ColorLinear, 0);
                }
                else if (mode == 3 && lighting.PrimaryLocalLights.TryGetValue(primaryIndex, out var local))
                {
                    data.Compiled.Y = local.IsSpotlight ? 3 : 2;
                    data.PrimaryPositionRadius = new Vector4(local.Origin, local.Radius);
                    data.PrimaryColor = new Vector4(local.ColorLinear, 0);
                    data.PrimaryDirectionOuter = new Vector4(local.Direction, local.OuterCos);
                    data.PrimaryInnerExponent = new Vector4(local.InnerCos, local.Exponent, 0, 0);
                }
            }
            data.Compiled.Z = !lines && !sky && _compiledPreview is null ? 1 : 0;
            Buffer* buffer = _sceneResources.Buffer((ulong)sizeof(DrawUniform), BufferUsage.Uniform, &data);
            var pipeline = pipelines.Camera(state, lines, terrain, ref previousState);
            bool caster = !lines && !sky && !water && !state.IsBlended && state.HasShadowMapTechnique;
            if (caster && state.ShadowAlphaTest.HasValue)
            {
                _shadowAlphaTextures.Add(material);
                if (blend is not null) _shadowAlphaTextures.Add(blend.Base.Name);
            }
            bool reflect = !lines && !water && !state.IsBlended;
            var draw = new SceneDraw(material, start, length, lines, sky, water, reflect, state.SortKey,
                lightmapIndex, primaryIndex, reflectionProbe, owner, (nint)pipeline, FrameGroup(pipeline),
                Constants(pipeline), caster ? Constants(_sunPipeline) : 0, caster ? Constants(_localShadowPipeline) : 0);
            _draws.Add(draw);
            if (owner is not null)
            {
                // The geometry workspace reuses its vertices once this scene is uploaded.
                Vector3[] positions = caster && PreviewLighting ? new Vector3[length] : [];
                for (int i = 0; i < positions.Length; i++)
                    positions[i] = vertices[start + i].Position;
                _physicsDraws.Add((owner, (nint)buffer, data.Model, positions));
            }
            if (start >= count && length > 0)
            {
                var appended = CollectionsMarshal.AsSpan(additionalVertices);
                _order.Add(draw, state, appended, count);
            }
            else
                _order.Add(draw, state, vertices);

            nint Constants(RenderPipeline* target) => ScenePipelines.BindDraw(_sceneResources, target, buffer);
        }
    }

    private SceneDrawOrder? UpdateEffects(GpuDevice gpu, ScenePipelines pipelines, Vector3 eye,
        Func<string, MaterialSource?>? resolveMaterial)
    {
        if (!HasActiveFxPreview && !HasActiveMapFxPreview)
        {
            ReleaseFxBuffers();
            return null;
        }

        var buffers = _fxBuffers ??= new SceneFxBuffers(gpu, this, pipelines);
        buffers.BeginFrame();
        if (_fxPreview is { HasDrawableElements: true } previewEffect)
        {
            if (_fxOutgoingPreview is { } previous && _fxTransitionClock.ElapsedMilliseconds < 350)
            {
                float progress = Math.Clamp(_fxTransitionClock.ElapsedMilliseconds / 350f, 0, 1);
                AddFx(previous.Sample(eye), 1 - progress);
                AddFx(previewEffect.Sample(eye), progress);
            }
            else
            {
                _fxOutgoingPreview = null;
                _fxTransitionClock.Reset();
                AddFx(previewEffect.Sample(eye), 1);
            }
        }
        if (_mapFxPreviews.Count != 0)
        {
            int remaining = 512;
            foreach (var (effect, owner, origin, orientation) in _mapFxPreviews
                         .OrderBy(item => Vector3.DistanceSquared(item.Origin, eye)))
            {
                if (remaining <= 0) break;
                int budget = Math.Min(128, remaining);
                var samples = effect.Sample(eye, origin, orientation, budget, out int spritesUsed, applyDistanceFade: true,
                    variationSeed: (uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner));
                remaining -= spritesUsed;
                AddFx(samples, 1);
            }
        }
        return buffers.Upload();

        void AddFx(IReadOnlyList<(string Material, FxPreviewVertex[] Vertices)> samples, float opacity)
        {
            foreach (var (material, sampled) in samples)
            {
                if (ResolveSource(material, resolveMaterial) is not { } source ||
                    source.Surface.SortKey == (int)MaterialSortKey.Distortion) continue;
                buffers.Add(material, source, sampled, opacity);
            }
        }
    }

    private void ReleaseFxBuffers()
    {
        _fxBuffers?.Dispose();
        _fxBuffers = null;
    }

    internal string? SetFxPreview(string? sourceDirectory, string? assetName, Vector3 origin, Matrix4x4 orientation)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || string.IsNullOrWhiteSpace(assetName))
        {
            StopFxPreview();
            return null;
        }
        try
        {
            FxSpritePreview preview = FxSpritePreview.Load(sourceDirectory, assetName, origin, orientation);
            if (!preview.HasDrawableElements)
            {
                StopFxPreview();
                return _fxPreviewNotice = $"FX '{assetName}' has no supported visual components. {preview.Notice}";
            }
            return SetFxPreviewInstance(preview, origin, orientation, blend: false,
                outlineFxMarkers: true, inheritPause: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException or JsonException or OverflowException)
        {
            StopFxPreview();
            _fxPreviewNotice = $"FX '{assetName}': {exception.Message}";
        }
        return _fxPreviewNotice;
    }

    internal string? SetFxPreview(FxSpritePreview prototype, Vector3 origin, Matrix4x4 orientation,
        bool blend = false) => SetFxPreviewInstance(prototype, origin, orientation, blend,
            outlineFxMarkers: false, inheritPause: true);

    private string? SetFxPreviewInstance(FxSpritePreview prototype, Vector3 origin, Matrix4x4 orientation,
        bool blend, bool outlineFxMarkers, bool inheritPause)
    {
        ArgumentNullException.ThrowIfNull(prototype);
        if (!prototype.HasDrawableElements)
        {
            StopFxPreview();
            return _fxPreviewNotice = $"FX has no supported visual components. {prototype.Notice}";
        }

        bool hadMarkerOutlines = _fxPreviewOutlinesMarkers || _mapFxPreviews.Count != 0;
        bool wasPaused = inheritPause && _fxPreview?.IsPaused == true;
        _fxOutgoingPreview = blend ? _fxPreview : null;
        _fxTransitionClock.Reset();
        if (_fxOutgoingPreview is not null && !wasPaused) _fxTransitionClock.Start();
        _fxPreview = prototype.CreateInstance(origin, orientation);
        _fxPreviewOutlinesMarkers = outlineFxMarkers;
        _fxPreview.SetPaused(wasPaused);
        if (hadMarkerOutlines != (_fxPreviewOutlinesMarkers || _mapFxPreviews.Count != 0))
            _sceneDirty = true;
        return _fxPreviewNotice = prototype.Notice;
    }

    internal void StopFxPreview()
    {
        if (_fxPreviewOutlinesMarkers && _mapFxPreviews.Count == 0) _sceneDirty = true;
        _fxPreview = null;
        _fxPreviewOutlinesMarkers = false;
        _fxOutgoingPreview = null;
        _fxTransitionClock.Reset();
        _fxPreviewNotice = null;
    }

    internal void SetFxPreviewPaused(bool paused)
    {
        _fxPreview?.SetPaused(paused);
        _fxOutgoingPreview?.SetPaused(paused);
        if (paused) _fxTransitionClock.Stop();
        else if (_fxOutgoingPreview is not null) _fxTransitionClock.Start();
    }

    internal void RestartFxPreview()
    {
        _fxPreview?.Restart();
        _fxOutgoingPreview = null;
        _fxTransitionClock.Reset();
    }

    internal void SetFxPreviewRepeat(bool repeat)
    {
        if (_fxPreview is not null) _fxPreview.Repeat = repeat;
    }

    internal void SetMapFxPreviewPaused(bool paused)
    {
        if (!HasActiveMapFxPreview) return;
        _mapFxPaused = paused;
        foreach (var (_, preview) in _mapFxInstances.Values)
            preview.SetPaused(paused);
    }

    internal void RestartMapFxPreview()
    {
        foreach (var (_, preview) in _mapFxInstances.Values)
            preview.Restart();
    }

    internal void UpdateMapFxPreviewTransforms()
    {
        for (int index = 0; index < _mapFxPreviews.Count; index++)
        {
            var (preview, owner, origin, orientation) = _mapFxPreviews[index];
            if (!owner.TryGetOrigin(out Vector3 currentOrigin)) continue;
            Matrix4x4 currentOrientation = EntityOrientation.Rotation(owner);
            if (origin != currentOrigin || orientation != currentOrientation)
                _mapFxPreviews[index] = (preview, owner, currentOrigin, currentOrientation);
        }
    }

    internal string? SetMapFxPreview(string? sourceDirectory,
        IReadOnlyList<(MapEntity Owner, string Name, Vector3 Origin, Matrix4x4 Orientation)> emitters)
    {
        _sceneDirty = true;
        _mapFxPreviews.Clear();
        _mapFxSourceNotice = _mapFxPreviewNotice = null;
        if (_mapFxAssetRoot != sourceDirectory || emitters.Count == 0)
        {
            _mapFxAssets.Clear();
            _mapFxInstances.Clear();
            _mapFxAssetRoot = sourceDirectory;
        }
        if (emitters.Count == 0)
        {
            _mapFxPaused = false;
            return null;
        }
        if (string.IsNullOrWhiteSpace(sourceDirectory))
        {
            _mapFxPaused = false;
            return _mapFxPreviewNotice = "Choose a raw library in the FX tab to preview placed effects.";
        }

        var described = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notices = new List<string>();
        foreach (var (owner, name, origin, orientation) in emitters)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                if (!notices.Contains("A placed FX has no asset name."))
                    notices.Add("A placed FX has no asset name.");
                continue;
            }
            if (!_mapFxAssets.TryGetValue(name, out var asset))
            {
                FxSpritePreview? loaded;
                string? notice = null;
                try
                {
                    loaded = FxSpritePreview.Load(sourceDirectory, name, Vector3.Zero, Matrix4x4.Identity);
                    if (!loaded.HasDrawableElements)
                        notice = $"FX '{name}' has no supported visual components. {loaded.Notice}";
                    else
                    {
                        loaded.SetPaused(_mapFxPaused);
                        if (!string.IsNullOrEmpty(loaded.Notice))
                            notice = $"FX '{name}': {loaded.Notice}";
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                   ArgumentException or NotSupportedException or JsonException or OverflowException)
                {
                    loaded = null;
                    notice = $"FX '{name}': {exception.Message}";
                }
                asset = (loaded, notice);
                _mapFxAssets.Add(name, asset);
            }
            if (described.Add(name) && asset.Notice is { } message) notices.Add(message);
            if (asset.Preview is { HasDrawableElements: true } preview)
            {
                if (!_mapFxInstances.TryGetValue(owner, out var instance) || instance.Name != name)
                {
                    instance = (name, preview.CreateInstance());
                    instance.Preview.SetPaused(_mapFxPaused);
                    _mapFxInstances[owner] = instance;
                }
                _mapFxPreviews.Add((instance.Preview, owner, origin, orientation));
            }
        }
        var activeOwners = new HashSet<MapEntity>(_mapFxPreviews.Select(item => item.Owner),
            ReferenceEqualityComparer.Instance);
        foreach (MapEntity obsolete in _mapFxInstances.Keys.Where(owner => !activeOwners.Contains(owner)).ToArray())
            _mapFxInstances.Remove(obsolete);
        foreach (string obsolete in _mapFxAssets.Keys.Where(name => !described.Contains(name)).ToArray())
            _mapFxAssets.Remove(obsolete);
        _mapFxSourceNotice = string.Join("; ", notices.Take(4));
        if (notices.Count > 4) _mapFxSourceNotice += $"; {notices.Count - 4} more FX notices";
        _mapFxPreviewNotice = _mapFxSourceNotice;
        if (!HasActiveMapFxPreview) _mapFxPaused = false;
        return _mapFxPreviewNotice;
    }
    internal void RefreshScene() => _sceneDirty = true;
    internal void SetPhysicsPlacementTransforms(IReadOnlyDictionary<MapEntity, Matrix4x4>? transforms)
    {
        _physicsTransforms = transforms;
        _sceneDirty = true;
    }

    internal void SetWalkPlayer(WalkPlayerPreview? preview)
    {
        ReleaseWalkBuffers();
        _walkPlayer = preview;
    }

    private void ReleaseWalkBuffers()
    {
        _walkBuffers?.Dispose();
        _walkBuffers = null;
    }

    internal void SetFoliagePreview(IReadOnlyList<(MapEntity Entity, XModelSource Model)> preview)
    {
        _foliagePreview = preview;
        _sceneDirty = true;
    }
    internal void ReloadTextures()
    {
        _texturesDirty = true;
        _sceneDirty = true;
    }

    internal void ClearDestructibleModels()
    {
        CancelDestructiblePreparation();
        _preparedModels.Clear();
    }

    internal void PrepareFxPreviewMaterials(IReadOnlyList<string> materials) =>
        _preparedFxMaterials = materials.Distinct(StringComparer.Ordinal).ToArray();
    internal XModelSource[] DestructibleModelsNeedingMesh(IReadOnlyList<XModelSource> models) =>
        models.Where(model => !_preparedModels.ContainsKey(model)).ToArray();
    internal Task<string?> PrepareDestructibleRendering(IReadOnlyList<XModelSource> models,
        IReadOnlyDictionary<XModelSource, PreparedPreviewModelMesh> meshData,
        IReadOnlyList<string> materials, string? notice)
    {
        if (_gpu is null) throw new InvalidOperationException("The camera WebGPU device is unavailable.");
        CancelDestructiblePreparation();
        foreach (var model in _preparedModels.Keys.Except<XModelSource>(models, ReferenceEqualityComparer.Instance).ToArray())
            _preparedModels.Remove(model);
        foreach (var (model, mesh) in meshData)
            _preparedModels[model] = mesh;
        _destructibleMaterials = materials;
        _destructibleNotice = notice;
        _destructiblePreparation = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _sceneDirty = true;
        return _destructiblePreparation.Task;
    }

    internal void CancelDestructiblePreparation(Task<string?>? preparation = null)
    {
        if (preparation is not null && !ReferenceEquals(_destructiblePreparation?.Task, preparation)) return;
        _destructiblePreparation?.TrySetCanceled();
        _destructiblePreparation = null;
        _destructibleMaterials = [];
        _destructibleNotice = null;
    }

    private static Matrix4x4 SunProjection((Vector3 Min, Vector3 Max) bounds, Vector3 toSun)
    {
        Vector3 center = (bounds.Min + bounds.Max) * 0.5f;
        Vector3 up = MathF.Abs(Vector3.Dot(toSun, Vector3.UnitZ)) < 0.95f
            ? Vector3.UnitZ : Vector3.UnitY;
        Matrix4x4 orientation = Matrix4x4.CreateLookAt(Vector3.Zero, -toSun, up);
        var (minimum, maximum) = TransformBounds((bounds.Min - center, bounds.Max - center), orientation);
        float padding = Math.Max(1, (maximum - minimum).Length() * 0.005f);
        minimum -= new Vector3(padding);
        maximum += new Vector3(padding);
        Vector3 span = maximum - minimum;
        if (!float.IsFinite(span.X) || !float.IsFinite(span.Y) || !float.IsFinite(span.Z) ||
            span.X <= 0 || span.Y <= 0 || span.Z <= 0)
            throw new InvalidOperationException("The sun shadow bounds are invalid.");
        Vector3 midpoint = (minimum + maximum) * 0.5f;
        var projection = new Matrix4x4(
            2 / span.X, 0, 0, 0,
            0, 2 / span.Y, 0, 0,
            0, 0, -1 / span.Z, 0,
            -2 * midpoint.X / span.X, -2 * midpoint.Y / span.Y,
            midpoint.Z / span.Z + 0.5f, 1);
        return Matrix4x4.CreateTranslation(-center) * orientation * projection;
    }

    internal static (Vector3 Min, Vector3 Max) TransformBounds((Vector3 Min, Vector3 Max) bounds, Matrix4x4 pose)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = Vector3.Transform(new Vector3(
                (corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z), pose);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return (min, max);
    }
    internal static bool IsRenderException(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or
        InvalidOperationException or ArgumentException or NotSupportedException or OverflowException;
    private void PublishStatus(string? error, bool failure = false)
    {
        if (Error == error && HasRenderingError == failure) return;
        Error = error;
        HasRenderingError = failure;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
    private void InvalidateMaterialGroups(IReadOnlySet<string> uploaded)
    {
        foreach (var (key, binding) in _materialGroups)
        {
            if (!uploaded.Contains(key.Name) && !Changed(_sources.GetValueOrDefault(key.Name)) &&
                !(_terrainBlends.TryGetValue(key.Name, out var blend) && (Changed(blend.First) || Changed(blend.Second))))
                continue;
            binding.Resources.Dispose();
            _materialGroups.Remove(key);
        }

        bool Changed(MaterialSource? source) => source is not null &&
            (uploaded.Contains(source.Name) || source.NormalMap is { } normal && uploaded.Contains(normal.Name) ||
             source.DetailMap is { } detail && uploaded.Contains(detail.Name) ||
             source.SpecularMap is { } specular && uploaded.Contains(specular.Name));
    }

    private void ClearBindings()
    {
        _bindings?.Dispose();
        foreach (var binding in _materialGroups.Values) binding.Resources.Dispose();
        _materialGroups.Clear();
        _skyGroups.Clear();
    }

    private bool PrepareWater(string material, MaterialSource source)
    {
        _activeWater.Add(material);
        if (_waves.ContainsKey(material)) return true;
        if (_waterErrors.ContainsKey(material) || _gpu is null) return false;
        try
        {
            _waves.Add(material, new SceneWaterSpectrum(_gpu, source));
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or
            UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
        {
            _waterErrors.Add(material, $"Water preview unavailable for '{material}' - {exception.Message}");
            return false;
        }
    }

    private void ClearWaves()
    {
        foreach (var wave in _waves.Values) wave.Dispose();
        _waves.Clear();
        _activeWater.Clear();
        _waterErrors.Clear();
    }

    internal void ReleaseResources()
    {
        ClearDestructibleModels();
        _preview?.Dispose();
        _preview = null;
        ClearBindings();
        ReleaseWalkBuffers();
        ReleaseFxBuffers();
        _sceneResources?.Dispose();
        _targets?.Dispose();
        _film?.Dispose();
        _reflections?.Dispose();
        _reflections = null;
        ClearWaves();
        _compiledLightmaps?.Dispose();
        _textures?.Dispose();
        _permanent?.Dispose();
        _gpu?.Dispose();
        _gpu = null;
        _bindings = _sceneResources = _targets = _permanent = null;
        _film = null;
        _textures = null;
        _compiledLightmaps = null;
        _pipelines = null;
        _depthSize = default;
        _filmView = null;
        _depthView = null;
        _vertexBuffers = null;
        _lightsBuffer = null;
        _localShadowView = null;
        _localShadowFrameGroups.Clear();
        _shadowLights = [];
        _lightOwners = [];
        _lightDirections = [];
        _frameGroups.Clear();
        _draws.Clear();
        _physicsDraws.Clear();
        _order.Clear();
        _sources.Clear();
        _sceneDirty = true;
    }
}
