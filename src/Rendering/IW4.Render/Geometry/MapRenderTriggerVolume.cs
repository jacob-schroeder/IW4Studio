using System.Numerics;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Codecs.MapEnts;

namespace IW4.Render.Geometry;

internal readonly struct MapRenderTriggerVolume(TriggerHull hull, TriggerSlab[] slabs)
{
    internal bool Contains(Vector3 localPoint) => TriggerGeometry.ContainsPoint(hull.Bounds, slabs, localPoint);

    internal static IEnumerable<MapRenderTriggerVolume> Read(MapTriggers triggers, int modelIndex)
    {
        if ((uint)modelIndex >= (uint)triggers.Models.Count)
            yield break;

        TriggerModel model = triggers.Models[modelIndex];
        int end = model.FirstHull + model.HullCount;
        if (end > triggers.Hulls.Count)
            yield break;

        for (int i = model.FirstHull; i < end; i++)
        {
            TriggerHull hull = triggers.Hulls[i];
            if (hull.FirstSlab + hull.SlabCount <= triggers.Slabs.Count)
                yield return new(hull, triggers.Slabs.Skip(hull.FirstSlab).Take(hull.SlabCount).ToArray());
        }
    }
}
