using System.Numerics;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Execution;
using IW4.Render.Materials;
using IW4.Render.SceneBuilding;
using IW4.Render.Shaders;
using IW4.Render.Techniques;
using IW4.Render.Textures;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Shaders;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapRsxMaterials
{
    private readonly GpuResources _resources;
    private readonly GpuTextures _textures;
    private readonly MapRenderScene? _scene;
    private readonly MapLightingAtlas? _atlas;
    private readonly MapShadowAtlas? _shadows;
    private readonly PreviewEnvironment? _preview;
    private readonly MapRsxConstants _constants;
    private readonly MapPipelineCache _cache;
    private readonly Dictionary<(int Frames, bool PositionFirst), FxCloudMesh> _cloudMeshes = [];

    internal MapRsxMaterials(MapPipelineCache pipelines, GpuResources resources, MapRenderScene scene,
        MapShaderEnvironment environment, MapLightingAtlas atlas, MapShadowAtlas shadows, GpuTextures textures)
        : this(pipelines, resources, textures, new MapRsxConstants(environment))
    {
        _scene = scene;
        _atlas = atlas;
        _shadows = shadows;
    }

    internal MapRsxMaterials(GpuDevice gpu, GpuResources resources, PreviewEnvironment preview)
        : this(new MapPipelineCache(gpu, resources), resources, new GpuTextures(gpu, resources),
            new MapRsxConstants(preview.Map?.Environment, preview.Outdoor))
    {
        _preview = preview;
    }

    private MapRsxMaterials(MapPipelineCache pipelines, GpuResources resources, GpuTextures textures, MapRsxConstants constants)
    {
        _resources = resources;
        _textures = textures;
        _constants = constants;
        _cache = pipelines;
    }

    private static readonly FragmentTargetOutputAvailability CameraOutput =
        TranslatedProgramCapability.CreateSurfaceAOutputAvailability();
    private TextureView* _black;
    private TextureView* _gray;
    private Sampler* _planeSampler;

    internal MapSurfaceDraw? Prepare(ShaderExecutionContract execution, RenderState state,
        IReadOnlyList<MapRenderWorldMaterialSamplerBinding> samplers, byte light, bool world,
        bool processedDepthAvailable = false, bool resolvedPostSunAvailable = false, RenderState? depthState = null,
        bool fx = false)
    {
        if (!execution.RendererProgramReady ||
            execution.VertexProgramIr is not { } vertex || execution.FragmentProgramIr is not { } fragment ||
            execution.ProgramVertexConstantDestinations.Count == 0 ||
            TranslatedProgramCapability.FindBlockers(execution.FragmentColorExports, CameraOutput).Count != 0)
            return null;

        Span<Vector4> rows = stackalloc Vector4[MapRsxConstants.RowCount];
        if (!_constants.TryWrite(execution, fragment, light, world, rows) || (!fx && (_constants.CloudFrames > 0 || _constants.FountainColor)))
            return null;

        if (!RsxFrameSamplers.TryResolve(execution, processedDepthAvailable,
                resolvedPostSunAvailable || _preview is not null, out var frame))
            return null;

        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[33];
        int count = 0;
        int probePair = -1;
        foreach (int unit in execution.ProgramSamplerDestinations)
        {
            if ((uint)unit >= 16)
                return null;
            // Renderer-owned images are RGBA. An authored texture can supply its own remap.
            rows[MapRsxConstants.Swizzle + unit] = new Vector4(2, 3, 4, 5);
            if (unit == frame.ProcessedFloatZ || unit == frame.ResolvedPostSun)
            {
                if (fragment.SamplerFeatureProfile.FeaturesFor(unit) != RsxFragmentSamplerFeatures.None)
                    return null;
                continue;
            }
            var shape = fragment.SamplerFeatureProfile.FeaturesFor(unit);
            if (shape == RsxFragmentSamplerFeatures.Cube && _preview?.Map is { DefaultProbe: { } probe } map &&
                UsesViewerProbe(samplers, unit))
            {
                probePair = count;
                BindTexture(map.Textures, probe, unit, entries[count..], rows);
            }
            else if (!BindSampler(unit, shape, execution.RuntimeSamplerRequirements, samplers, light, entries[count..], rows))
                return null;
            count += 2;
        }

        var program = _cache.Programs.Plan(vertex, fragment, state, _constants, out int[] inputs, frame,
            depthState, out var depthProgram);
        if (!program.HasValue)
            return null;

        RenderPipeline* depth = depthProgram.HasValue ? _cache.Get(depthProgram.Value) : null;
        RenderPipeline* pipeline = _cache.Get(program.Value);
        FxCloudMesh? mesh = null;
        if (_constants.CloudFrames > 0)
        {
            const int position = (int)RsxVertexInputAttribute.Position;
            const int uv = (int)RsxVertexInputAttribute.TextureCoordinate0;
            if (inputs is not ([position, uv] or [uv, position])) return null;
            var key = (_constants.CloudFrames, inputs[0] == position);
            if (!_cloudMeshes.TryGetValue(key, out mesh))
                _cloudMeshes.Add(key, mesh = new FxCloudMesh(_resources, key.Item1, key.Item2));
        }
        ulong size = (ulong)rows.Length * (uint)sizeof(Vector4);
        fixed (Vector4* source = rows)
        {
            entries[count++] = new BindGroupEntry
            {
                Binding = 32, Size = size, Buffer = _resources.Buffer(size, BufferUsage.Uniform, source)
            };
        }
        BindGroup* material = _resources.Bind(pipeline, 1, entries[..count]);
        var prepass = depth == null ? null : new MapSurfaceDraw(depth, _resources.Bind(depth, 1, entries.Slice(count - 1, 1)));
        var draw = new MapSurfaceDraw(pipeline, material, inputs, _constants.Animated, frame, prepass, mesh);
        if (probePair >= 0)
            _preview?.Map?.Track(draw, entries[..count], probePair);
        return draw;
    }

    private static bool UsesViewerProbe(IReadOnlyList<MapRenderWorldMaterialSamplerBinding> samplers, int unit) =>
        samplers.Any(sampler => sampler.Binding.Identity.SamplerDest == unit &&
            sampler.Binding.ExternalResourceIdentity == XModelRenderAuthoredPass.ViewerReflectionProbeResourceIdentity);

    private bool BindSampler(int unit, RsxFragmentSamplerFeatures shape,
        IReadOnlyList<ShaderRuntimeSamplerRequirement> requirements,
        IReadOnlyList<MapRenderWorldMaterialSamplerBinding> samplers, byte light,
        Span<BindGroupEntry> entries, Span<Vector4> rows)
    {
        uint binding = (uint)unit * 2;
        Texture? texture = null;
        foreach (var requirement in requirements)
        {
            if (requirement.Destination != unit)
                continue;
            switch (requirement.ResourceKind)
            {
                case ShaderRuntimeSamplerResourceKind.ModelLightingAtlas:
                    if (shape != RsxFragmentSamplerFeatures.Volume)
                        return false;
                    if (_preview is not null)
                        _preview.BindLighting(entries, binding);
                    else if (_atlas?.CoordinatesByObject is not null)
                        GpuTextures.Bind(entries, binding, _atlas.View, _atlas.Sampler);
                    else
                        return false;
                    return true;
                case ShaderRuntimeSamplerResourceKind.SunShadowAtlas:
                case ShaderRuntimeSamplerResourceKind.SpotShadowAtlas:
                    if (_shadows is null || shape != RsxFragmentSamplerFeatures.Shadow)
                        return false;
                    int lane = requirement.ResourceKind == ShaderRuntimeSamplerResourceKind.SunShadowAtlas ? 2 : 3;
                    rows[MapRsxConstants.Draw][lane] = unit;
                    GpuTextures.Bind(entries, binding, _shadows.View, _shadows.Sampler);
                    return true;
                case ShaderRuntimeSamplerResourceKind.CinematicPlane:
                    if (shape != RsxFragmentSamplerFeatures.None)
                        return false;
                    BindIdleCinematicPlane(requirement.CodeSamplerArgument, binding, entries);
                    return true;
                case ShaderRuntimeSamplerResourceKind.LightAttenuation:
                    if (_scene is null || light >= _scene.SceneLightAttenuationTextures.Count)
                        return false;
                    texture = _scene.SceneLightAttenuationTextures[light];
                    if (texture is null)
                        return false;
                    break;
                case ShaderRuntimeSamplerResourceKind.Outdoor:
                    texture = (_scene?.Outdoor ?? _preview?.Outdoor)?.Image;
                    if (texture is null)
                        return false;
                    break;
                default:
                    return false;
            }
            break;
        }
        if (texture is null)
        {
            foreach (var sampler in samplers)
            {
                if (sampler.Binding.Identity.SamplerDest == unit)
                {
                    if (_preview is not null && shape == RsxFragmentSamplerFeatures.Cube &&
                        sampler.Binding.ExternalResourceIdentity == XModelRenderAuthoredPass.ViewerReflectionProbeResourceIdentity)
                    {
                        _preview.BindReflection(entries, binding);
                        return true;
                    }
                    texture = sampler.Binding.Texture;
                    break;
                }
            }
        }

        if (texture is null ||
            (texture.Target, shape) is not ((TextureTarget.Texture2D, RsxFragmentSamplerFeatures.None) or
                (TextureTarget.TextureCube, RsxFragmentSamplerFeatures.Cube)))
            return false;
        BindTexture(_textures, texture, unit, entries, rows);
        return true;
    }

    private static void BindTexture(GpuTextures textures, Texture texture, int unit,
        Span<BindGroupEntry> entries, Span<Vector4> rows)
    {
        textures.Bind(entries, (uint)unit * 2, texture);
        rows[MapRsxConstants.Swizzle + unit] = GpuTextures.ChannelSelectors(texture.RsxTextureCommandState);
        rows[MapRsxConstants.Bias + unit / 4][unit % 4] = texture.DecodedSamplerState.MipLodBias;
    }

    private void BindIdleCinematicPlane(MaterialTextureSource source, uint binding, Span<BindGroupEntry> entries)
    {
        // default_mp.elf 0x3451F0 binds $black to Y/A and $gray to Cr/Cb when no movie is playing.
        if (_planeSampler == null)
        {
            _black = CreateSolidView([0, 0, 0, 255]);
            _gray = CreateSolidView([128, 128, 128, 128]);
            _planeSampler = _resources.LinearSampler();
        }
        bool chroma = source is MaterialTextureSource.CinematicCr or MaterialTextureSource.CinematicCb;
        GpuTextures.Bind(entries, binding, chroma ? _gray : _black, _planeSampler);
    }

    private TextureView* CreateSolidView(ReadOnlySpan<byte> rgba)
    {
        var image = _resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _resources.Write(image, 0, 1, 1, 4, rgba);
        return _resources.View(image);
    }
}
