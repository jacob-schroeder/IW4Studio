using System.Numerics;
using IW4.Render.Geometry;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.Scheduling.StaticModels;
using IW4.Render.Transforms;
using IW4.Render.Visibility;

namespace IW4.Render.WebGpu.Maps;

internal sealed class MapDynamicDraws
{
    private readonly int[] _lods;
    private readonly bool[] _visible;
    private readonly int[] _sunViews;

    internal MapRenderDynamicEntities Scene { get; }
    internal bool IsSelected(int id, int lod) => _visible[id] && _lods[id] == lod;

    internal MapDynamicDraws(MapRenderDynamicEntities scene)
    {
        Scene = scene;
        _lods = new int[scene.Entities.Count];
        _visible = new bool[scene.Entities.Count];
        _sunViews = new int[scene.Entities.Count];
    }

    internal void SelectSunViews(MapRenderWorldDpvsSunShadowFrame frame)
    {
        for (int i = 0; i < Scene.Entities.Count; i++)
        {
            RenderBounds bounds = Scene.Entities[i].GameBounds;
            var box = new MapRenderWorldDpvsBounds(bounds.Min.X, bounds.Min.Y, bounds.Min.Z,
                bounds.Max.X, bounds.Max.Y, bounds.Max.Z);
            _sunViews[i] = PartitionMask(box, frame.Partition0) | PartitionMask(box, frame.Partition1);
        }
    }

    private static int PartitionMask(MapRenderWorldDpvsBounds bounds, MapRenderWorldDpvsSunShadowPartitionClipSet partition) =>
        MapRenderWorldDpvsAabbPlaneTester.IsOutside(bounds, partition.FrustumPlaneSpan)
            ? 0
            : 1 << (int)partition.ViewIndex;

    internal bool Casts(int id, int lod, int tile, int spotLight)
    {
        if (_lods[id] != lod)
            return false;
        if (spotLight == 0)
            return (_sunViews[id] & (1 << ((int)MapRenderWorldDpvsViewIndex.SunShadowPartition0 + tile))) != 0;

        // 0x350178 permits a linked spot to submit an off-view model via
        // 0x3668B8. A brush must have entered one of the three DPVS views.
        var entity = Scene.Entities[id];
        return (entity.Model is not null || _visible[id] || _sunViews[id] != 0) && entity.LinkedTo(spotLight);
    }

    internal void Update(Vector3 camera, Matrix4x4 viewProjection)
    {
        Span<Vector4> planes = stackalloc Vector4[MapRenderCameraFrustum.PlaneCount];
        MapRenderCameraFrustum.BuildPlanes(
            Matrix4x4.Transpose(RenderCoordinateConverter.RenderToGameMatrix) * viewProjection, planes);
        Vector3 eye = RenderCoordinateConverter.RenderToGamePosition(camera);
        for (int i = 0; i < Scene.Entities.Count; i++)
        {
            var entity = Scene.Entities[i];
            int lod = 0;
            if (entity.Model is { } model)
            {
                MapRenderStaticModelLodSelector.TrySelectForCameraDistance(
                    model, Vector3.Distance(eye, entity.Placement.Origin), 1f, 1f, 1f, out lod);
            }

            // An off-camera object may still cast into either sun partition.
            _lods[i] = lod;
            _visible[i] = MapRenderCameraFrustum.Intersects(entity.GameBounds, planes);
            _sunViews[i] = 0;
        }
    }
}
