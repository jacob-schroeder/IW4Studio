using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Render.SceneBuilding;
using IW4.Render.Textures;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

// The map owns the cubemaps. Only material bindings live for the equipped rig.
internal sealed unsafe class MapViewModelLighting
{
    private readonly IReadOnlyList<GfxReflectionProbe> _origins;
    private readonly Dictionary<byte, Texture> _probes = [];
    private readonly List<(MapSurfaceDraw Draw, BindGroupEntry[] Entries, int Pair)> _materials = [];
    private readonly Dictionary<Texture, nint[]> _bindings = new(ReferenceEqualityComparer.Instance);
    private Texture? _current;

    internal MapShaderEnvironment Environment { get; }
    internal GpuTextures Textures { get; }
    internal GfxLightGrid? Grid { get; }
    internal Texture? DefaultProbe { get; }

    internal MapViewModelLighting(MapRenderScene scene, MapShaderEnvironment environment, GpuTextures textures)
    {
        Environment = environment;
        Textures = textures;
        var world = scene.WorldSource?.World;
        Grid = world?.LightGrid is { Colors.Count: > 0 } grid ? grid : null;
        _origins = world?.WorldDraw.ReflectionProbeOrigins ?? [];
        var samplers = scene.TexturedBatches.SelectMany(batch => batch.MaterialSamplers)
            .Concat(scene.InstancedTexturedBatches.SelectMany(batch => batch.MaterialSamplers));
        foreach (var sampler in samplers)
        {
            if (sampler.RuntimeTextureIdentity is not { Kind: MapRenderWorldRuntimeTextureKind.ReflectionProbe } id ||
                sampler.Binding.Texture is not { Target: TextureTarget.TextureCube } cube)
                continue;
            DefaultProbe ??= cube;
            // Swizzle and mip bias are compiled into the material's constant rows.
            if (cube.RsxTextureCommandState.TexSwizzlePayload == DefaultProbe.RsxTextureCommandState.TexSwizzlePayload &&
                cube.DecodedSamplerState.MipLodBias == DefaultProbe.DecodedSamplerState.MipLodBias)
                _probes.TryAdd(id.Ordinal, cube);
        }
    }

    internal void Track(MapSurfaceDraw draw, ReadOnlySpan<BindGroupEntry> entries, int pair) =>
        _materials.Add((draw, entries.ToArray(), pair));

    internal void UpdateProbe(Vector3 eye, GpuResources resources)
    {
        if (_materials.Count == 0 || DefaultProbe is null) return;
        if (_current is null)
        {
            _current = DefaultProbe;
            _bindings.Add(DefaultProbe, _materials.Select(item => (nint)item.Draw.Material).ToArray());
        }
        byte index = PreparedDynamicEntities.NearestProbe(_origins, eye);
        Texture probe = _probes.GetValueOrDefault(index, DefaultProbe);
        if (ReferenceEquals(probe, _current)) return;
        if (!_bindings.TryGetValue(probe, out var bindings))
        {
            bindings = new nint[_materials.Count];
            for (int i = 0; i < _materials.Count; i++)
            {
                var (draw, entries, pair) = _materials[i];
                Textures.Bind(entries.AsSpan(pair), entries[pair].Binding, probe);
                bindings[i] = (nint)resources.Bind(draw.Pipeline, 1, entries);
            }
            _bindings.Add(probe, bindings);
        }
        for (int i = 0; i < bindings.Length; i++)
            _materials[i].Draw.Material = (BindGroup*)bindings[i];
        _current = probe;
    }
}
