using System.Numerics;
using IW4.Render.Geometry;
using IW4.Render.Lighting;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using static IW4.Render.Lighting.ModelLightingAtlasLayout;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapLightingAtlas
{
    private readonly GpuResources _resources;
    private readonly Texture* _image;
    private readonly MapRenderStaticModelLightingAtlas? _source;
    private readonly MapRenderStaticModelLightingWorkingSet? _cache;
    private readonly uint[] _litLods = [];
    private readonly bool[] _requested = [];
    private readonly byte[] _physical = [];

    internal Vector4[]? CoordinatesByObject { get; }
    internal TextureView* View { get; }
    internal Sampler* Sampler { get; }

    internal MapLightingAtlas(GpuResources resources, MapRenderScene scene,
        IReadOnlyList<MapRenderInstancedTexturedBatch> models)
    {
        _resources = resources;
        Sampler = resources.LinearSampler();
        if (scene.StaticModelLightingAtlas is not { } atlas)
        {
            Texture* empty = resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.TextureBinding, depth: 1, dimension: TextureDimension.Dimension3D);
            View = resources.View(empty, dimension: TextureViewDimension.Dimension3D);
            return;
        }

        var litLods = new uint[atlas.EntryCount];
        foreach (var batch in models)
        {
            if (!MapRenderStaticModelLightingContract.TryCreate(batch.ShaderExecution, out _))
                continue;
            foreach (var instance in batch.Instances)
            {
                if ((uint)instance.ObjectIndex < (uint)litLods.Length)
                    litLods[instance.ObjectIndex] |= 1u << batch.LodIndex;
            }
        }

        byte[] physical = (byte[])atlas.RgbaBytes.Clone();
        // Dynamic entities can fill the whole dynamic range. Pin emitter tiles
        // immediately below that range, outside the recyclable static cache.
        int capacity = StaticEntryCapacity - (scene.MapFx?.LightingTiles.Length / TileByteCount ?? 0);
        CopyTiles(scene.DynamicEntities?.LightingTiles, StaticEntryCapacity);
        CopyTiles(scene.MapFx?.LightingTiles, capacity);

        void CopyTiles(ReadOnlySpan<byte> tiles, int entry)
        {
            for (int offset = 0; offset < tiles.Length; offset += TileByteCount)
                MapRenderStaticModelLightingAtlas.CopyTileToPhysicalAtlas(
                    tiles.Slice(offset, TileByteCount), entry++, physical);
        }

        _image = resources.Image(Width, Height, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, depth: Depth, dimension: TextureDimension.Dimension3D);
        View = resources.View(_image, dimension: TextureViewDimension.Dimension3D);
        var cache = new MapRenderStaticModelLightingWorkingSet(atlas.EntryCount, capacity);
        CoordinatesByObject = cache.CoordinatesByObject;
        var requested = Array.ConvertAll(litLods, mask => mask != 0);
        if (requested.Count(value => value) <= capacity)
        {
            // Most maps fit all LODs at once. Release CPU staging after the initial upload.
            cache.UpdateFrame(requested);
        }
        else
        {
            // Handles 1..7168 are shared by static placements. Never permanently
            // assign them in object order when a map needs more than that.
            _source = atlas;
            _cache = cache;
            _physical = physical;
            _litLods = litLods;
            _requested = requested;
        }
        Upload(atlas, cache, physical);
    }

    internal bool Update(ReadOnlySpan<bool> visible, ReadOnlySpan<int> lods)
    {
        if (_cache is null || _source is null)
            return false;

        for (int i = 0; i < _requested.Length; i++)
            _requested[i] = i < visible.Length && visible[i] && (_litLods[i] & (1u << lods[i])) != 0;

        _cache.UpdateFrame(_requested);
        if (_cache.DirtyAssignments.IsEmpty)
            return false;

        Upload(_source, _cache, _physical);
        return true;
    }

    private void Upload(MapRenderStaticModelLightingAtlas atlas, MapRenderStaticModelLightingWorkingSet cache, byte[] physical)
    {
        foreach (var assignment in cache.DirtyAssignments)
            atlas.CopySourceTileToPhysicalAtlas(assignment.ObjectIndex, assignment.EntryIndex, physical);
        _resources.Write(_image, 0, Width, Height, Width * 4, physical, depth: Depth);
    }
}
