using System.Numerics;
using IW4.Game.Assets.ComWorld;
using IW4.Render.SceneBuilding;
using IW4.Render.Scheduling.Lighting;
using IW4.Render.Shaders;
using IW4.Render.Transforms;

namespace IW4.Render.WebGpu.Maps;

// Event20 rows 0..5. World and light positions use the same absolute frame,
// so the shader's subtraction cancels the native eye offset.
internal readonly record struct MapSceneLight(
    Vector4 Position, Vector4 Diffuse, Vector4 Specular,
    Vector4 SpotDirection, Vector4 SpotFactors, Vector4 FalloffPlacement)
{
    internal bool IsLocal => Position.W > 0;

    internal static MapSceneLight[] Create(MapRenderWorldEvent20SceneLightFrameInput? frame)
    {
        if (frame is null)
            return [];

        var lights = new MapSceneLight[frame.SceneLightCount];
        for (int index = 1; index < lights.Length; index++)
        {
            var light = frame.GetSceneLight(index);
            bool local = light.Type is GfxLightType.Spot or GfxLightType.Omni;
            if (!local && light.Type != GfxLightType.Directional)
                continue;
            if (local && (light.Definition is null || light.AttenuationImageWidth is null || light.Radius <= 0))
                continue;
            bool spot = light.Type == GfxLightType.Spot;
            if (spot && light.CosHalfFovInner == light.CosHalfFovOuter)
                continue;

            var rows = MapRenderWorldEvent20SceneLightDirectCodeConstantProducer.ProduceRows(frame, index, Vector3.Zero);
            lights[index] = new MapSceneLight(
                Transform(rows[0]), Value(rows[1]), Value(rows[2]),
                spot ? Transform(rows[3]) : default,
                spot ? Value(rows[4]) : default,
                local ? Value(rows[^1]) : default);
        }
        return lights;
    }

    private static Vector4 Transform(DirectCodeConstantRow row)
    {
        var xyz = new Vector3(row.Value.X, row.Value.Y, row.Value.Z);
        return new Vector4(RenderCoordinateConverter.GameToRenderPosition(xyz), row.Value.W);
    }

    private static Vector4 Value(DirectCodeConstantRow row) =>
        new(row.Value.X, row.Value.Y, row.Value.Z, row.Value.W);
}
