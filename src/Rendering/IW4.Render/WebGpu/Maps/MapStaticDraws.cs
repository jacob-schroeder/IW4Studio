using System.Numerics;
using IW4.Render.Geometry;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.Scheduling.StaticModels;
using IW4.Render.Visibility;

namespace IW4.Render.WebGpu.Maps;

internal sealed class MapStaticDraws
{
    private readonly IReadOnlyList<MapRenderStaticModelSchedulingInfo> _scheduling;
    private readonly int[] _lods;
    private readonly bool[] _visible;
    private readonly MapLightingAtlas _atlas;

    internal Vector4[]? LightingCoordinates => _atlas.CoordinatesByObject;

    internal MapStaticDraws(MapRenderScene scene,
        IReadOnlyList<MapRenderInstancedTexturedBatch> batches,
        MapLightingAtlas atlas)
    {
        _atlas = atlas;
        int capacity = 0;
        foreach (var row in scene.StaticModelScheduling)
            capacity = Math.Max(capacity, row.ObjectIndex + 1);
        foreach (var batch in batches)
        {
            foreach (var instance in batch.Instances)
                capacity = Math.Max(capacity, instance.ObjectIndex + 1);
        }

        _visible = new bool[capacity];
        _lods = new int[capacity];
        // The selector overwrites scheduled rows each frame. Placements with
        // incomplete bounds keep the original prepared mesh.
        foreach (var batch in scene.InstancedTexturedBatches)
        {
            foreach (var instance in batch.Instances)
            {
                if ((uint)instance.ObjectIndex < (uint)capacity)
                    _lods[instance.ObjectIndex] = batch.LodIndex;
            }
        }

        var available = new uint[capacity];
        foreach (var batch in batches)
        {
            if ((uint)batch.LodIndex >= 32)
                continue;
            foreach (var instance in batch.Instances)
                available[instance.ObjectIndex] |= 1u << batch.LodIndex;
        }
        _scheduling = scene.StaticModelScheduling.Select(row =>
        {
            uint mask = row.RenderableLodMask & available[row.ObjectIndex];
            return mask == row.RenderableLodMask ? row : row with { RenderableLodMask = mask };
        }).ToArray();
    }

    internal bool IsSelected(int id, int lod) => _visible[id] && _lods[id] == lod;

    internal void Update(RenderCamera camera, Matrix4x4 viewProjection,
        MapRenderWorldDpvsViewVisibility? visibility)
    {
        Span<Vector4> planes = stackalloc Vector4[MapRenderCameraFrustum.PlaneCount];
        MapRenderCameraFrustum.BuildPlanes(viewProjection, planes);
        // TU1.14 0x342938 applies CullDist before 0x298FE8 selects the
        // scale-adjusted LOD. Use the shared viewer's unit view scales.
        MapRenderStaticModelLodSelector.SelectFrame(_scheduling, camera, planes, visibility, _visible, _lods);
        _atlas.Update(_visible, _lods);
    }
}
