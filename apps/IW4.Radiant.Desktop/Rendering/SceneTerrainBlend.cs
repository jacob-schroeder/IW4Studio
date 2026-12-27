using System.Numerics;
using IW4.Game.Assets.Material;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using Silk.NET.WebGPU;

namespace IW4.Radiant.Desktop.Rendering;

// Keep the source meshes independent. Only intact, adjacent decal grids can
// share a camera draw. Edits to topology or RGB paint restore separate draws.
internal sealed record SceneTerrainBlend(MaterialSource Base, MaterialSource First, MaterialSource? Second)
{
    internal string Key => $"\0terrain:{Base.Name}\0{First.Name}\0{Second?.Name}";

    internal void SetUniforms(ref DrawUniform draw, bool shaders)
    {
        draw.OverlayTint1 = Tint(First);
        draw.OverlayTint2 = Second is null ? Vector4.Zero : Tint(Second);
        if (!shaders) return;
        draw.OverlayEnvironment1 = Environment(First);
        if (Second is not null) draw.OverlayEnvironment2 = Environment(Second);
        if (First.DetailMap is not null) draw.OverlayDetail = new(First.DetailScale, 1, 0);
        else if (Second?.DetailMap is not null) draw.OverlayDetail = new(Second.DetailScale, 2, 0);

        static Vector4 Tint(MaterialSource source) => new(source.ColorTint,
            source.TechniqueSetBasename == "wc_unlit_multiply_lin" ? -1 : 1);
        static Vector4 Environment(MaterialSource source) => source.EnvMapParms with
        {
            W = (source.NormalMap is null ? 0 : 1) + (source.SpecularMap is null ? 0 : 2)
        };
    }

    internal unsafe void Bind(Span<BindGroupEntry> entries, SceneMaterialTextures textures, bool shaders)
    {
        BindMap(entries, 14, First);
        BindMap(entries[2..], 16, shaders ? First.NormalMap : null, true);
        BindMap(entries[4..], 18, shaders ? First.SpecularMap : null);
        BindMap(entries[6..], 20, Second);
        BindMap(entries[8..], 22, shaders ? Second?.NormalMap : null, true);
        BindMap(entries[10..], 24, shaders ? Second?.SpecularMap : null);
        BindMap(entries[12..], 26, shaders ? First.DetailMap ?? Second?.DetailMap : null, true);

        void BindMap(Span<BindGroupEntry> pair, uint binding, MaterialSource? source, bool normal = false)
        {
            pair[0] = new BindGroupEntry { Binding = binding, TextureView = textures.Layer(source, normal) };
            pair[1] = new BindGroupEntry { Binding = binding + 1, Sampler = textures.SamplerFor(source) };
        }
    }

    internal static SceneTerrainBlend? Match(IReadOnlyList<MapTerrain> surfaces, int index,
        MaterialSource? material, Func<string, MaterialSource?>? resolve)
    {
        if (material is null || resolve is null || index + 1 >= surfaces.Count ||
            !material.TechniqueSetBasename.StartsWith("w_l_sm_r0c0", StringComparison.Ordinal)) return null;
        MapTerrain terrain = surfaces[index];
        MaterialSource? first = Overlay(1, MaterialSortKey.DecalBottom1);
        if (first is null) return null;
        MaterialSource? second = Overlay(2, MaterialSortKey.DecalBottom2);
        if (first.DetailMap is not null && second?.DetailMap is not null) return null;
        return new SceneTerrainBlend(material, first, second);

        MaterialSource? Overlay(int slot, MaterialSortKey order)
        {
            if (index + slot >= surfaces.Count) return null;
            MapTerrain overlay = surfaces[index + slot];
            MaterialSource? source = resolve(overlay.Material);
            if (source is null || source.Surface.SortKey != (int)order || source.Surface.DepthWrite ||
                source.TechniqueSetBasename is not ("wc_l_sm_b0c0n0s0" or "wc_l_sm_b0c0n0sf0" or "wc_unlit_multiply_lin") ||
                !source.Surface.IsBlended || terrain.IsCurve || overlay.IsCurve ||
                terrain.Width != overlay.Width || terrain.Height != overlay.Height ||
                terrain.Smoothing != overlay.Smoothing ||
                !terrain.Vertices.AsSpan().SequenceEqual(overlay.Vertices) ||
                !terrain.EdgeFlags.AsSpan().SequenceEqual(overlay.EdgeFlags)) return null;
            foreach (var color in overlay.Colors)
                if (color.X != 1 || color.Y != 1 || color.Z != 1) return null;
            return source;
        }
    }

    internal static SceneVertex Combine(in SceneVertex vertex, in SceneVertex first, in SceneVertex second) =>
        new(vertex.Position, vertex.Normal, vertex.Uv, new Vector4(1, first.Color.W, second.Color.W, 1),
            vertex.SunIndex, new Vector4(first.Uv.X, first.Uv.Y, second.Uv.X, second.Uv.Y));
}
