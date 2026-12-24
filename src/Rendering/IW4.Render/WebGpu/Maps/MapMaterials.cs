using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Geometry;
using IW4.Render.Lighting;
using IW4.Render.Materials;
using IW4.Render.Techniques;
using IW4.Render.Textures;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Texture = IW4.Render.Textures.Texture;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapMaterials(
    GpuResources resources, MapRenderScene scene, MapLightingAtlas atlas,
    GpuTextures textures, MapSceneLight[] lights)
{
    private const int MaskSlot = MapRenderScene.MaxColorLayerCount;
    private const int SecondarySlot = MaskSlot + 1;
    private const int NormalSlot = SecondarySlot + 1;
    private const int SpecularSlot = NormalSlot + 3;
    private const int ProbeSlot = SpecularSlot + 3;
    private const int AtlasBinding = MapMaterialParameters.TextureCount * 2;
    private const int UniformBinding = AtlasBinding + 2;

    private readonly IReadOnlyList<Texture?> _attenuation = scene.SceneLightAttenuationTextures;
    private readonly Texture?[] _slots = new Texture?[MapMaterialParameters.TextureCount];
    private TextureView* _emptyCube;

    internal static bool SamplesShadow(ShaderExecutionContract execution) =>
        execution.RuntimeSamplerRequirements.Any(requirement => requirement.ResourceKind is
            ShaderRuntimeSamplerResourceKind.SunShadowAtlas or ShaderRuntimeSamplerResourceKind.SpotShadowAtlas);

    internal BindGroup* Sky(RenderPipeline* pipeline, Texture texture)
    {
        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[2];
        textures.Bind(entries, UniformBinding + 1, texture);
        return resources.Bind(pipeline, 1, entries);
    }

    internal MapSurfaceDraw World(RenderPipeline* pipeline, MapRenderTexturedBatch batch, bool receivesShadow) =>
        Surface(pipeline, batch.Pass, batch.State, batch.ShaderExecution, batch.Texture,
            batch.ColorLayers, batch.MaterialSamplers, batch.SceneLightIndex, receivesShadow,
            isStaticModel: false, batch.LightmapTexture, ambientProbe: false);

    internal static MapRenderStaticInstanceLightingPayload Lighting(ShaderExecutionContract execution) =>
        execution.ConstantDestinations.Any(constant =>
            constant.CodeConstantSourceRow == FrameDirectCodeConstants.StaticModelLightProbeAmbientRowIndex)
            ? MapRenderStaticInstanceLightingPayload.LightProbeAmbient
            : MapRenderStaticInstanceLightingPayload.BaseLightingCoords;

    internal MapSurfaceDraw Model(RenderPipeline* pipeline, MapRenderInstancedTexturedBatch batch, bool receivesShadow)
    {
        bool ambientProbe = Lighting(batch.ShaderExecution) == MapRenderStaticInstanceLightingPayload.LightProbeAmbient;
        return Surface(pipeline, batch.Pass, batch.State, batch.ShaderExecution, batch.Texture,
            batch.ColorLayers, batch.MaterialSamplers, batch.SceneLightIndex, receivesShadow,
            isStaticModel: true, null, ambientProbe);
    }

    private MapSurfaceDraw Surface(
        RenderPipeline* pipeline,
        MaterialPassIdentity pass,
        RenderState state,
        ShaderExecutionContract execution,
        Texture primary,
        IReadOnlyList<MaterialColorLayer> layers,
        IReadOnlyList<MapRenderWorldMaterialSamplerBinding> samplers,
        byte lightIndex,
        bool receivesShadow,
        bool isStaticModel,
        Texture? visibility,
        bool ambientProbe)
    {
        Array.Clear(_slots);
        _slots[MaskSlot] = visibility;
        BindMaterialTextures(samplers);
        AlphaTestMode alpha = AlphaTest.Resolve(state) ??
            throw new NotSupportedException($"Unsupported alpha test on '{pass.MaterialName}'.");
        RsxShaderPackerMode packer = RsxShaderPacker.Resolve(execution.FragmentProgramControl, state, false);
        var contract = MapRenderGenericMaterialFallbackContract.Create(isStaticModel, execution, layers);
        int lighting = MapRenderEditorPreviewLightingPlanner.ShouldApplyGenericMaterialLighting(pass) ? 1 : 0;
        if (_slots[SecondarySlot] is not null)
            lighting = 2;
        else if (contract.UsesStaticModelLighting && atlas.CoordinatesByObject is not null)
            lighting = 3;
        else if (ambientProbe)
            lighting = 4;

        int count = Math.Clamp(layers.Count, 1, MapRenderScene.MaxColorLayerCount);
        var parameters = new MapMaterialParameters
        {
            Options = new Vector4(count, (float)alpha, lighting, RsxShaderPacker.ConvertsToSrgb(packer) ? 1 : 0),
            Transfer = new Vector4(RsxShaderPacker.RequiresPremultipliedSourceRgb(state) ? 1 : 0,
                contract.ColorInputLinearizationMask, 0, 0)
        };
        if (lightIndex < lights.Length &&
            (visibility is not null || contract.StaticModelLightingAddsDirectionalDiffuse || ambientProbe))
        {
            MapSceneLight light = lights[lightIndex];
            light = light with { Diffuse = light.Diffuse with { W = receivesShadow ? lightIndex : 0 } };
            if (light.IsLocal && isStaticModel)
                _slots[MaskSlot] = _attenuation[lightIndex];
            parameters.Light = visibility is not null || contract.StaticModelLightingAddsDirectionalSpecular
                ? light
                : light with { Specular = Vector4.Zero };
        }
        parameters.SetMaterialConstants(execution.ConstantDestinations);
        parameters.SetColorInputs(execution, isStaticModel, layers.Count);
        _slots[0] = layers.Count == 0 ? primary : layers[0].Texture;
        for (int i = 1; i < count; i++)
        {
            _slots[i] = layers[i].Texture;
            parameters.SetLayer(i, layers[i], execution.PixelProgram.Name);
        }

        return new MapSurfaceDraw(pipeline, BindSurface(pipeline, primary, parameters), animated: parameters.HasUvMotion);
    }

    private BindGroup* BindSurface(RenderPipeline* pipeline, Texture primary, MapMaterialParameters parameters)
    {
        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[UniformBinding + 1];
        int mask = 0;
        for (int i = 0; i < ProbeSlot; i++)
        {
            if (_slots[i] is not null)
                mask |= 1 << i;
            Texture texture = _slots[i] ?? primary;
            if (texture.Target != TextureTarget.Texture2D)
                throw new InvalidDataException($"'{texture.Name}' is not a 2D surface texture.");
            textures.Bind(entries[(i * 2)..], (uint)i * 2, texture);
            parameters.SetTexture(i, texture);
        }
        if (_slots[ProbeSlot] is { Target: TextureTarget.TextureCube } cube)
        {
            mask |= 1 << ProbeSlot;
            textures.Bind(entries[(ProbeSlot * 2)..], ProbeSlot * 2, cube);
            parameters.SetTexture(ProbeSlot, cube);
        }
        else
        {
            // The common layout needs a cube even when this pass never samples it.
            if (_emptyCube == null)
                _emptyCube = resources.View(resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1,
                    TextureUsage.TextureBinding, depth: 6), dimension: TextureViewDimension.DimensionCube);
            entries[ProbeSlot * 2] = new BindGroupEntry { Binding = ProbeSlot * 2, TextureView = _emptyCube };
            entries[ProbeSlot * 2 + 1] = new BindGroupEntry { Binding = ProbeSlot * 2 + 1, Sampler = atlas.Sampler };
        }
        parameters.Transfer.Z = mask;
        ulong size = (ulong)sizeof(MapMaterialParameters);
        Buffer* constants = resources.Buffer(size, BufferUsage.Uniform, &parameters);
        entries[AtlasBinding] = new BindGroupEntry { Binding = AtlasBinding, TextureView = atlas.View };
        entries[AtlasBinding + 1] = new BindGroupEntry { Binding = AtlasBinding + 1, Sampler = atlas.Sampler };
        entries[UniformBinding] = new BindGroupEntry { Binding = UniformBinding, Buffer = constants, Size = size };
        return resources.Bind(pipeline, 1, entries);
    }

    private void BindMaterialTextures(IReadOnlyList<MapRenderWorldMaterialSamplerBinding> samplers)
    {
        foreach (var sampler in samplers)
        {
            int slot = sampler.RuntimeTextureIdentity?.Kind switch
            {
                MapRenderWorldRuntimeTextureKind.ReflectionProbe => ProbeSlot,
                MapRenderWorldRuntimeTextureKind.SecondaryLightmap => SecondarySlot,
                _ => sampler.Binding.EditorTextureRole switch
                {
                    EditorMaterialTextureRole.BaseNormal => NormalSlot,
                    EditorMaterialTextureRole.NormalLayer1 => NormalSlot + 1,
                    EditorMaterialTextureRole.NormalLayer2 => NormalSlot + 2,
                    EditorMaterialTextureRole.BaseSpecular => SpecularSlot,
                    EditorMaterialTextureRole.SpecularLayer1 => SpecularSlot + 1,
                    EditorMaterialTextureRole.SpecularLayer2 => SpecularSlot + 2,
                    _ => -1
                }
            };
            if (slot >= 0)
                _slots[slot] = sampler.Binding.Texture;
        }
    }
}
