using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Lighting;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

// Matches Frame in Frame.wgsl.
internal struct MapFrame
{
    internal Matrix4x4 ViewProjection;
    private Vector4 _camera;
    private Vector4 _instanceOrigin;
    private Vector4 _ambient;
    private Vector4 _sunDirection;
    private Vector4 _sunDiffuse;
    private Vector4 _fogColor;
    private Vector4 _linearFogColor;
    private Vector4 _sunFogColor;
    private Vector4 _linearSunFogColor;
    private Vector4 _fog;
    private Vector4 _sunFog;
    private Vector4 _sunFogDirection;
    private Vector4 _lightingTransform;
    internal MapShadowFrame Shadows;
    private Vector4 _depthProjection;

    private Matrix4x4 _gameView;
    private Matrix4x4 _projection;
    private Matrix4x4 _gameViewProjection;
    private Vector4 _gameTime;
    private Vector4 _clipScale;
    private Vector4 _clipOffset;
    private Vector4 _zNear;
    internal Matrix4x4 OutdoorLookup;
    internal MapFxLightFrame FxLights;

    internal static unsafe BindGroup* Bind(GpuResources resources, RenderPipeline* pipeline,
        Buffer* constants, TextureView* depth = null, TextureView* postSun = null, Sampler* sampler = null)
    {
        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[4];
        entries[0] = new BindGroupEntry { Buffer = constants, Size = (ulong)sizeof(MapFrame) };
        int count = 1;
        if (depth != null)
            entries[count++] = new BindGroupEntry { Binding = 1, TextureView = depth };
        if (postSun != null)
        {
            GpuTextures.Bind(entries[count..], 2, postSun, sampler);
            count += 2;
        }
        return resources.Bind(pipeline, 0, entries[..count]);
    }

    internal void SetTime(double seconds)
    {
        _camera.W = (float)(seconds % FrameDirectCodeConstants.GameTimeWrapSeconds);
        _gameTime = MapRsxConstants.Vector(FrameDirectCodeConstants.ProduceGameTimeValue(_camera.W));
    }

    internal void SetCamera(RenderCamera camera, MapRenderPixelExtent size, bool eyeRelativeInstances = false)
    {
        _camera = new Vector4(camera.Position, 0);
        _instanceOrigin = eyeRelativeInstances ? Vector4.Zero : _camera;
        Matrix4x4 projection = camera.ProjectionMatrix(size.AspectRatio);
        Matrix4x4 view = camera.ViewMatrix();
        ViewProjection = view * projection;

        // Native world rows subtract the eye before view rotation.
        view.Translation = Vector3.Zero;
        _gameView = Matrix4x4.Transpose(RenderCoordinateConverter.RenderToGameMatrix) * view;
        _projection = projection;
        _gameViewProjection = _gameView * projection;
        var clip = FrameDirectCodeConstants.ProduceClipSpaceLookup(
            size.Width, size.Height, 0, 0, size.Width, size.Height);
        _clipScale = MapRsxConstants.Vector(clip.Scale);
        _clipOffset = MapRsxConstants.Vector(clip.Offset);
        _zNear = MapRsxConstants.Vector(FrameDirectCodeConstants.ProduceZNearValue(camera.NearPlane));
        // PS3 ProcessedFloatZ (target 8, image slot 5) uses half the display extent.
        _depthProjection = new Vector4(
            projection.M33, projection.M43,
            Math.Max(1, size.Width >> 1), Math.Max(1, size.Height >> 1));
    }

    internal static MapFrame Create(MapRenderScene scene)
    {
        MapRenderEditorPreviewLightingPlan lighting = scene.EditorPreviewLighting ??
            MapRenderEditorPreviewLightingPlanner.Create(null);
        var primary = MapRenderEditorPreviewPrimaryLightInvocationPolicy.Resolve(
            scene.EditorPreviewVision?.Vision?.PrimaryLight, useHeroLighting: false);
        Vector3 diffuse = lighting.HasDirectionalSun
            ? MapRenderEditorDirectCodeConstantProducers.ProduceDirectionalSunLinearColors(lighting, primary).Diffuse
            : Vector3.Zero;

        MapRenderGenericFogPlan fog = MapRenderGenericFogPlanner.Resolve(
            true, scene.EditorPreviewActiveFog, scene.EditorPreviewAtmosphere, false);
        MapRenderGenericFogPlan linear = MapRenderGenericFogPlanner.Resolve(
            true, scene.EditorPreviewActiveFog, scene.EditorPreviewAtmosphere, true);
        var frame = new MapFrame
        {
            _ambient = new Vector4(lighting.AmbientColor, 0),
            _sunDirection = new Vector4(lighting.DirectionalSunDirection, 0),
            _sunDiffuse = new Vector4(diffuse, 0),
            _fogColor = new Vector4(fog.FogColor, 0),
            _linearFogColor = new Vector4(linear.FogColor, 0),
            _sunFogColor = new Vector4(fog.SunFogColor, 0),
            _linearSunFogColor = new Vector4(linear.SunFogColor, 0),
            _fog = fog.UsesActiveFog
                ? new Vector4(fog.FogDistanceScale, fog.FogDistanceBias, fog.FogMinimumVisibility, 2)
                : new Vector4(fog.AtmosphereStartDistance, fog.AtmosphereEndDistance,
                    fog.AtmosphereMaxOpacity, fog.IsEnabled ? 1 : 0),
            _sunFog = new Vector4(fog.SunFogDistanceScale, fog.SunFogEndCosine,
                fog.SunFogAngularScale, fog.SunFogEnabled ? 1 : 0),
            _sunFogDirection = new Vector4(fog.SunFogDirection, 0),
            _lightingTransform = ModelLightingAtlasLayout.SamplerTransform
        };
        frame.OutdoorLookup = scene.Outdoor?.Matrix ?? default;
        if (scene.MapFx?.LightAttenuation is { } attenuation)
            frame.FxLights.SetFalloff(attenuation);
        return frame;
    }
}
