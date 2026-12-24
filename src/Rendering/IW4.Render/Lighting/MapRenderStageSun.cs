using System.Numerics;
using IW4.Game.Assets.MapEnts;
using IW4.Render.Geometry;

namespace IW4.Render.Lighting;

// R_RenderScene selects the first containing stage in file order, falling
// back to stage zero. Only the trigger hulls used by stages need to survive.
internal sealed class MapRenderStageSun
{
    private readonly byte _defaultLight;
    private readonly List<(Stage Stage, MapRenderTriggerVolume Volume)> _volumes = [];

    internal MapRenderStageSun(MapEntsAsset entities)
    {
        _defaultLight = entities.Stages[0].SunPrimaryLightIndex;
        MapTriggers triggers = entities.Trigger;
        for (int index = 1; index < entities.Stages.Count; index++)
        {
            Stage stage = entities.Stages[index];
            foreach (var volume in MapRenderTriggerVolume.Read(triggers, stage.TriggerIndex))
                _volumes.Add((stage, volume));
        }
    }

    internal int LightAt(Vector3 eye)
    {
        foreach (var (stage, volume) in _volumes)
        {
            var origin = new Vector3(stage.Origin.X, stage.Origin.Y, stage.Origin.Z);
            if (volume.Contains(eye - origin))
                return stage.SunPrimaryLightIndex;
        }
        return _defaultLight;
    }
}
