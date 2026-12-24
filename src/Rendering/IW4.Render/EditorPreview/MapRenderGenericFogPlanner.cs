using System.Numerics;

using IW4.Render.Execution;
using IW4.Render.Execution.Fog;
using IW4.Render.Shaders;
using IW4.Render.Transforms;

namespace IW4.Render.EditorPreview;

public enum MapRenderGenericFogSource
{
    Disabled = 0,
    ActiveFog,
    EditorAtmosphere
}

public readonly record struct MapRenderGenericFogPlan(
    MapRenderGenericFogSource Source,
    Vector3 FogColor,
    Vector3 SunFogColor,
    float AtmosphereStartDistance,
    float AtmosphereEndDistance,
    float AtmosphereMaxOpacity,
    float FogDistanceScale,
    float FogDistanceBias,
    float FogMinimumVisibility,
    bool SunFogEnabled,
    Vector3 SunFogDirection,
    float SunFogDistanceScale,
    float SunFogEndCosine,
    float SunFogAngularScale)
{
    public bool IsEnabled =>
        Source != MapRenderGenericFogSource.Disabled;

    public bool UsesActiveFog =>
        Source == MapRenderGenericFogSource.ActiveFog;
}

/// <summary>
/// Adapts the PS3 frame-fog rows consumed by translated programs
/// to the generic EditorPreview shader. Caller-owned atmosphere remains a
/// separate linear-distance fallback only when no active fog state exists.
/// </summary>
public static class MapRenderGenericFogPlanner
{
    public static MapRenderGenericFogPlan Resolve(
        bool fogRenderingEnabled,
        MapRenderActiveFogState? activeFog,
        MapRenderEditorPreviewAtmospherePlan? atmosphere,
        bool shaderConsumesLinearFogColor)
    {
        if (!fogRenderingEnabled)
            return default;
        if (activeFog is not null)
            return FromActiveFog(
                activeFog,
                shaderConsumesLinearFogColor);
        if (atmosphere?.IsEnabled == true)
            return FromAtmosphere(atmosphere);
        return default;
    }

    private static MapRenderGenericFogPlan FromActiveFog(
        MapRenderActiveFogState activeFog,
        bool shaderConsumesLinearFogColor)
    {
        IReadOnlyDictionary<int, ShaderConstantValue> rows =
            FrameDirectCodeConstants
                .ProduceFogRows(
                    fogRenderingEnabled: true,
                    activeFog)
                .ToDictionary(
                    row => row.SourceRowIndex,
                    row => row.Value);
        ShaderConstantValue fogRow =
            rows[FrameDirectCodeConstants.FogRowIndex];
        ShaderConstantValue fogColor = rows[
            shaderConsumesLinearFogColor
                ? FrameDirectCodeConstants.FogColorLinearRowIndex
                : FrameDirectCodeConstants.FogColorGammaRowIndex];

        bool sunFogEnabled = activeFog.SunFog.Enabled;
        ShaderConstantValue sunFogColor = fogColor;
        ShaderConstantValue sunFogConstants = default;
        Vector3 renderSunFogDirection = Vector3.Zero;
        if (sunFogEnabled)
        {
            sunFogColor = rows[
                shaderConsumesLinearFogColor
                    ? FrameDirectCodeConstants.SunFogColorLinearRowIndex
                    : FrameDirectCodeConstants.SunFogColorGammaRowIndex];
            sunFogConstants =
                rows[FrameDirectCodeConstants.SunFogConstantsRowIndex];
            ShaderConstantValue gameDirection =
                rows[FrameDirectCodeConstants.SunFogDirectionRowIndex];
            renderSunFogDirection = RenderCoordinateConverter
                .GameToRenderPosition(new Vector3(
                    gameDirection.X,
                    gameDirection.Y,
                    gameDirection.Z));
        }

        return new(
            MapRenderGenericFogSource.ActiveFog,
            ToVector3(fogColor),
            ToVector3(sunFogColor),
            AtmosphereStartDistance: 0f,
            AtmosphereEndDistance: 1f,
            AtmosphereMaxOpacity: 0f,
            FogDistanceScale: fogRow.Z,
            FogDistanceBias: fogRow.W,
            FogMinimumVisibility: fogRow.Y,
            sunFogEnabled,
            renderSunFogDirection,
            SunFogDistanceScale: sunFogConstants.X,
            SunFogEndCosine: sunFogConstants.Y,
            SunFogAngularScale: sunFogConstants.Z);
    }

    private static MapRenderGenericFogPlan FromAtmosphere(
        MapRenderEditorPreviewAtmospherePlan atmosphere) =>
        new(
            MapRenderGenericFogSource.EditorAtmosphere,
            atmosphere.FogColor,
            atmosphere.FogColor,
            atmosphere.StartDistance,
            atmosphere.EndDistance,
            atmosphere.MaxOpacity,
            FogDistanceScale: 0f,
            FogDistanceBias: 0f,
            FogMinimumVisibility: 1f,
            SunFogEnabled: false,
            SunFogDirection: Vector3.Zero,
            SunFogDistanceScale: 0f,
            SunFogEndCosine: 0f,
            SunFogAngularScale: 0f);

    private static Vector3 ToVector3(
        ShaderConstantValue value) =>
        new(value.X, value.Y, value.Z);
}
