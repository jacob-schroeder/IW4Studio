using System.Numerics;
using IW4.Game.Assets.ComWorld;
using IW4.Render.Lighting;
using IW4.Render.SceneBuilding;
using IW4.Render.Scheduling.Clear;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.Scheduling.Lighting;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Maps;

// Pack the two native atlases side by side. This keeps the surface shader
// within WebGPU's 16 sampled textures and samplers per stage.
internal sealed unsafe class MapShadowAtlas
{
    internal const int SunTiles = MapRenderWorldDpvsSunShadowFullSetupState.ViewerTileCount;
    private const int SunSize = MapRenderWorldDpvsSunShadowFullSetupState.ViewerTileSize;
    private const int SpotSize = MapRenderSpotShadowAtlasLayout.TileSize;
    private readonly GpuDevice _gpu;
    private readonly MapRenderWorldSceneSource? _source;
    private readonly bool[] _allocated;
    private readonly MapRenderStageSun? _stages;
    private readonly MapRenderWorldEvent20SceneLightFrameInput? _lights;
    private readonly MapRenderSunShadowFrameSequence _frames = new();
    private readonly MapRenderSunShadowCasterCatalogProvider? _catalog;
    private readonly MapRenderSpotShadowPlanner? _spots;
    private readonly MapShadowCasters? _casters;
    private readonly MapDynamicDraws? _dynamicDraws;
    private MapRenderWorldDpvsNormalCameraVisibilityProvider? _visibility;
    private MapRenderWorldDpvsCameraOnlyVisibilityCache? _cameraVisibility;
    private Vector3 _direction;
    private long _revision;
    private WebGPU Api => _gpu.Api;

    internal MapRenderWorldDpvsThreeViewFrame? Visibility { get; private set; }
    internal bool IsAllocated(int light) => (uint)light < (uint)_allocated.Length && _allocated[light];
    internal bool IsFading { get; private set; }
    internal TextureView* View { get; }
    internal Sampler* Sampler { get; }

    internal MapShadowAtlas(GpuDevice gpu, GpuResources resources, GpuTextures textures,
        MapRenderScene scene, MapRenderWorldEvent20SceneLightFrameInput? lights, MapDynamicDraws? dynamicDraws)
    {
        _gpu = gpu;
        _source = scene.WorldSource;
        _stages = scene.StageSun;
        _lights = lights;
        _allocated = new bool[lights?.SceneLightCount ?? 0];
        _dynamicDraws = dynamicDraws;
        if (_source is not null && lights is not null &&
            (scene.SunShadowWorldCasterBatches.Count != 0 || scene.SunShadowStaticCasterBatches.Count != 0 ||
             scene.DynamicEntities is { Casters.Count: > 0 }) &&
            (scene.ShadowAllocatedWorldTexturedBatches.Count != 0 ||
             scene.ShadowAllocatedStaticModelTexturedBatches.Count != 0 ||
             scene.DynamicEntities?.Models.Any(batch => MapMaterials.SamplesShadow(batch.ShaderExecution)) == true))
        {
            _catalog = new MapRenderSunShadowCasterCatalogProvider(_source.World);
            if (scene.TechniqueVariants is { } techniques)
                _spots = MapRenderSpotShadowPlanner.TryCreate(_source, lights, techniques);
            _casters = new MapShadowCasters(gpu, resources, textures, scene, _spots is not null, dynamicDraws);
        }
        View = resources.View(resources.Image(_casters is null ? 1 : SunSize + SpotSize,
            _casters is null ? 1 : SunSize * SunTiles, TextureFormat.Depth24Plus, 1,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding));
        Sampler = resources.LinearSampler(compare: CompareFunction.Less);
    }

    internal bool TryAdvanceFades(TimeSpan elapsed, ref MapShadowFrame frame)
    {
        if (_spots is null || !_spots.TryAdvanceFades(elapsed, out var fades))
            return false;
        frame.SpotFade = fades;
        IsFading = _spots.IsFading;
        return true;
    }

    internal MapShadowFrame Render(CommandEncoder* encoder, RenderCamera camera, MapRenderPixelExtent size,
        TimeSpan elapsed, out MapRenderWorldDpvsViewVisibility? cameraView, GpuFrameTimer? timer)
    {
        Array.Clear(_allocated);
        Visibility = null;
        cameraView = null;
        IsFading = false;
        if (_source is null)
            return default;

        var far = new MapRenderNormalCameraFarPlaneState(rZFar: 0, rendererFallback: camera.FarPlane);
        if (_lights is null || _catalog is null || _casters is null)
        {
            _cameraVisibility ??= new MapRenderWorldDpvsCameraOnlyVisibilityCache();
            cameraView = _cameraVisibility.Build(_source.World, camera, size, far).Visibility;
            return default;
        }

        Vector3 eye = RenderCoordinateConverter.RenderToGamePosition(camera.Position);
        int sun = _stages?.LightAt(eye) ?? _source.World.SunPrimaryLightIndex;
        Vector3 direction = Vector3.Zero;
        if (sun > 0 && sun < _lights.SceneLightCount && _lights.GetSceneLight(sun) is
            { Type: GfxLightType.Directional } light && light.Direction.LengthSquared() > 0)
            direction = Vector3.Normalize(light.Direction);

        var visibility = BuildVisibility(_source, camera, size, far, direction, out var sunClips);
        cameraView = visibility.CompletedViews.FirstOrDefault(view => view.ViewIndex == MapRenderWorldDpvsViewIndex.Camera);
        if (sunClips is null)
            return default;

        var sunFrame = _frames.BeginFrame(++_revision, visibility);
        var frame = sunFrame.Frame;
        Visibility = frame;
        var catalog = direction == Vector3.Zero ? null : _catalog.BuildFastWorker(frame).Catalog;
        var spots = _spots?.CreateFramePlans(frame, elapsed);
        IsFading = _spots?.IsFading == true;
        if (catalog is null && spots is not { Count: > 0 })
            return default;

        var depth = new RenderPassDepthStencilAttachment
        {
            View = View, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Store, DepthClearValue = 1
        };
        var descriptor = new RenderPassDescriptor { DepthStencilAttachment = &depth };
        RenderPassEncoder* pass = GpuPipeline.BeginPass(Api, encoder, descriptor, timer);
        MapShadowFrame result = default;
        try
        {
            if (catalog is not null)
            {
                _dynamicDraws?.SelectSunViews(sunClips);
                DrawSun(pass, _casters, catalog, sunFrame);
                if (sunFrame.TryGetAtlasReady(out _))
                {
                    result.SetSun(frame.Projection, direction);
                    // 0x366630 admits directional lights aligned to the stage sun.
                    for (int i = 1; i < _allocated.Length; i++)
                    {
                        var candidate = _lights.GetSceneLight(i);
                        _allocated[i] = candidate.Type == GfxLightType.Directional &&
                            Vector3.Dot(direction, candidate.Direction) > 0.9999f;
                    }
                }
            }

            if (spots is not null)
            {
                foreach (var plan in spots)
                {
                    int slot = plan.Entry.AtlasSlot;
                    SetTile(pass, SunSize, slot, SpotSize);
                    if (_casters.Draw(pass, SunTiles + slot, plan.Entry.CasterViewProjection, frame.Projection.CameraOrigin,
                        plan.WorldSurfaceIndices, plan.StaticDrawInstances, plan.Entry.SceneLightIndex))
                    {
                        result.SetSpot(plan.Entry);
                        _allocated[plan.Entry.SceneLightIndex] = true;
                    }
                }
            }
        }
        finally
        {
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }
        _gpu.Check();
        return result;
    }

    private MapRenderWorldDpvsVisibilityBuildResult BuildVisibility(
        MapRenderWorldSceneSource source, RenderCamera camera, MapRenderPixelExtent extent,
        MapRenderNormalCameraFarPlaneState far, Vector3 direction, out MapRenderWorldDpvsSunShadowFrame? sunClips)
    {
        // R_RenderScene still sets up both visibility views without a sun.
        Vector3 axis = direction == Vector3.Zero ? Vector3.UnitZ : direction;
        if (_visibility is null || _direction != axis)
        {
            _visibility = new MapRenderWorldDpvsNormalCameraVisibilityProvider(
                "WEBGPU_FULL_SUN_SHADOW", source.AssetPoolRevisionAtConstruction,
                MapRenderWorldDpvsSunShadowFullSetupState.CreateViewerProfile(axis));
            _direction = axis;
        }

        return _visibility.Build(source.World, camera, extent, far, out sunClips);
    }

    private void DrawSun(RenderPassEncoder* pass, MapShadowCasters casters,
        MapRenderSunShadowCasterCatalog catalog, MapRenderSunShadowFramePublication publication)
    {
        var frame = publication.Frame;
        for (int i = 0; i < SunTiles; i++)
        {
            SetTile(pass, 0, i, SunSize);
            var partition = catalog.GetPartition(i);
            if (!casters.Draw(pass, i, frame.Projection.WorldToClip(i), frame.Projection.CameraOrigin,
                    partition.WorldSurfaceIndices, partition.StaticDrawInstances))
                return;

            publication.RecordPartitionDrawCompleted(frame.Revision, i == 0
                ? MapRenderWorldDpvsViewIndex.SunShadowPartition0
                : MapRenderWorldDpvsViewIndex.SunShadowPartition1);
        }
    }

    private void SetTile(RenderPassEncoder* pass, uint x, int index, uint size)
    {
        uint y = (uint)index * size;
        Api.RenderPassEncoderSetViewport(pass, x, y, size, size, 0, 1);
        Api.RenderPassEncoderSetScissorRect(pass, x, y, size, size);
    }
}
