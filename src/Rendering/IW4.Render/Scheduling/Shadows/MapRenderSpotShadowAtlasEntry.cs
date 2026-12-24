using System.Numerics;
using IW4.Render.Transforms;

namespace IW4.Render.Scheduling.Shadows;

/// <summary>
/// Exact per-light projection payload retained from allocation through
/// same-revision atlas publication.
/// </summary>
public sealed class MapRenderSpotShadowAtlasEntry
{
    internal MapRenderSpotShadowAtlasEntry(
        int sceneLightIndex,
        int atlasSlot,
        Matrix4x4 casterViewProjection,
        Matrix4x4 shadowLookupMatrix,
        float fade)
    {
        if (sceneLightIndex <= 0)
            throw new ArgumentOutOfRangeException(nameof(sceneLightIndex));
        if ((uint)atlasSlot >=
            MapRenderSpotShadowAtlasLayout.MaximumEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(atlasSlot));
        }
        if (!RenderNumerics.IsFinite(casterViewProjection))
        {
            throw new ArgumentException(
                "The spot-shadow caster projection must be finite.",
                nameof(casterViewProjection));
        }
        if (!RenderNumerics.IsFinite(shadowLookupMatrix))
        {
            throw new ArgumentException(
                "The spot-shadow lookup matrix must be finite.",
                nameof(shadowLookupMatrix));
        }
        if (!float.IsFinite(fade) || fade is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fade),
                "The spot-shadow fade must be between zero and one.");
        }

        SceneLightIndex = sceneLightIndex;
        AtlasSlot = atlasSlot;
        CasterViewProjection = casterViewProjection;
        ShadowLookupMatrix = shadowLookupMatrix;
        Fade = fade;
    }

    public int SceneLightIndex { get; }

    public int AtlasSlot { get; }

    public Matrix4x4 CasterViewProjection { get; }

    /// <summary>
    /// World-coordinate lookup source. Draw-time derived-matrix resolution
    /// applies the normal-camera eye offset to this exact matrix.
    /// </summary>
    public Matrix4x4 ShadowLookupMatrix { get; }

    public float Fade { get; }
}
