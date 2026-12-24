using System.Numerics;
using IW4.Game.Assets.ComWorld;
using IW4.Render.Scheduling.Lighting;
using IW4.Render.Transforms;

namespace IW4.Render.Scheduling.Shadows;

/// <summary>
/// Pure PS3 spot projection and normal four-tile atlas lookup calculation.
/// Invalid light rows fail closed instead of publishing a guessed projection.
/// </summary>
internal static class MapRenderSpotShadowProjectionCalculator
{
    private const float NearPlane = 1f;
    private static readonly float MinimumOuterCosine =
        BitConverter.Int32BitsToSingle(unchecked((int)0x3A83126F));
    private static readonly float MaximumOuterCosine =
        BitConverter.Int32BitsToSingle(unchecked((int)0x3F7FBE77));

    internal static bool TryCreateAtlasEntry(
        MapRenderWorldEvent20SceneLight light,
        int sceneLightIndex,
        int atlasSlot,
        float fade,
        out MapRenderSpotShadowAtlasEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(light);
        if (sceneLightIndex <= 0)
            throw new ArgumentOutOfRangeException(nameof(sceneLightIndex));
        if ((uint)atlasSlot >=
            MapRenderSpotShadowAtlasLayout.MaximumEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(atlasSlot));
        }
        if (!float.IsFinite(fade) || fade is < 0f or > 1f)
            throw new ArgumentOutOfRangeException(nameof(fade));

        entry = null;
        if (light.Type != GfxLightType.Spot ||
            !light.CanUseShadowMap ||
            !RenderNumerics.IsFinite(light.Origin) ||
            !RenderNumerics.IsFinite(light.Direction) ||
            !float.IsFinite(light.Radius) ||
            !(light.Radius > NearPlane) ||
            !float.IsFinite(light.CosHalfFovOuter))
        {
            return false;
        }

        float directionLength = light.Direction.Length();
        if (!(directionLength > 0f) || !float.IsFinite(directionLength))
            return false;

        Vector3 axis0 = -light.Direction / directionLength;
        if (!TryCreatePerpendicular(axis0, out Vector3 axis2))
            return false;
        Vector3 axis1 = Vector3.Cross(axis2, axis0);
        if (!RenderNumerics.IsFinite(axis1))
            return false;

        float outerCosine = Math.Clamp(
            light.CosHalfFovOuter,
            MinimumOuterCosine,
            MaximumOuterCosine);
        float tanHalfFov =
            MathF.Sqrt(1f - outerCosine * outerCosine) / outerCosine;
        if (!(tanHalfFov > 0f) || !float.IsFinite(tanHalfFov))
            return false;

        Matrix4x4 view =
            Matrix4x4.CreateTranslation(-light.Origin) *
            RenderViewerMatrixMath.CreateRotationOnlyView(
                axis0,
                axis1,
                axis2);
        Matrix4x4 projection =
            RenderViewerMatrixMath.CreateFiniteProjection(
                tanHalfFov,
                tanHalfFov,
                NearPlane,
                light.Radius);
        Matrix4x4 casterViewProjection = view * projection;
        Matrix4x4 lookup = CreateNormalAtlasLookup(
            casterViewProjection,
            atlasSlot);
        entry = new MapRenderSpotShadowAtlasEntry(
            sceneLightIndex,
            atlasSlot,
            casterViewProjection,
            lookup,
            fade);
        return true;
    }

    private static bool TryCreatePerpendicular(
        Vector3 forward,
        out Vector3 perpendicular)
    {
        float xSquared = forward.X * forward.X;
        float ySquared = forward.Y * forward.Y;
        float zSquared = forward.Z * forward.Z;
        int leastAxis = xSquared > ySquared ? 1 : 0;
        float selectedSquared = leastAxis == 0 ? xSquared : ySquared;
        if (selectedSquared > zSquared)
            leastAxis = 2;

        float selected = leastAxis switch
        {
            0 => forward.X,
            1 => forward.Y,
            _ => forward.Z
        };
        perpendicular = -forward * selected;
        switch (leastAxis)
        {
            case 0:
                perpendicular.X += 1f;
                break;
            case 1:
                perpendicular.Y += 1f;
                break;
            default:
                perpendicular.Z += 1f;
                break;
        }

        float length = perpendicular.Length();
        if (!(length > 0f) || !float.IsFinite(length))
            return false;
        perpendicular /= length;
        return RenderNumerics.IsFinite(perpendicular);
    }

    private static Matrix4x4 CreateNormalAtlasLookup(
        Matrix4x4 viewProjection,
        int atlasSlot)
    {
        const float xScale = 0.5f;
        const float xShift = 0.5f;
        const float yScale = -0.125f;
        float yShift = (2 * atlasSlot + 1) * 0.125f;
        return new Matrix4x4(
            viewProjection.M11 * xScale + viewProjection.M14 * xShift,
            viewProjection.M12 * yScale + viewProjection.M14 * yShift,
            viewProjection.M13,
            viewProjection.M14,
            viewProjection.M21 * xScale + viewProjection.M24 * xShift,
            viewProjection.M22 * yScale + viewProjection.M24 * yShift,
            viewProjection.M23,
            viewProjection.M24,
            viewProjection.M31 * xScale + viewProjection.M34 * xShift,
            viewProjection.M32 * yScale + viewProjection.M34 * yShift,
            viewProjection.M33,
            viewProjection.M34,
            viewProjection.M41 * xScale + viewProjection.M44 * xShift,
            viewProjection.M42 * yScale + viewProjection.M44 * yShift,
            viewProjection.M43,
            viewProjection.M44);
    }
}
