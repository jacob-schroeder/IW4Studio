using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Shaders;

namespace IW4.Render.Execution;

internal static class TranslatedProgramDirectCodeConstantRows
{
    internal static IReadOnlyList<string> FindBlockers(
        IReadOnlyList<ShaderConstantDestination> constantDestinations,
        IReadOnlyList<CodePixelConstantPatchPlan> codePixelConstantPatchPlans)
    {
        ArgumentNullException.ThrowIfNull(constantDestinations);
        ArgumentNullException.ThrowIfNull(codePixelConstantPatchPlans);
        CollectRequirements(constantDestinations, codePixelConstantPatchPlans, out _, out var blockers);
        return Array.AsReadOnly(blockers.ToArray());
    }

    internal static void CollectRequirements(
        IReadOnlyList<ShaderConstantDestination>
            constantDestinations,
        IReadOnlyList<CodePixelConstantPatchPlan>
            codePixelConstantPatchPlans,
        out SortedSet<ushort> requiredRows,
        out SortedSet<string> blockers)
    {
        blockers = new SortedSet<string>(StringComparer.Ordinal);
        requiredRows = new SortedSet<ushort>();

        foreach (ShaderConstantDestination constant in
                 constantDestinations.Where(constant =>
                     constant.ArgumentType.EndsWith(
                         "VertexConst",
                         StringComparison.Ordinal) &&
                     constant.CodeConstantSourceRow.HasValue))
        {
            ushort sourceRow = constant.CodeConstantSourceRow!.Value;
            if (!IsSupportedSourceRow(sourceRow) || sourceRow == (ushort)MaterialConstantSource.ParticleCloudColor)
            {
                blockers.Add(
                    $"codeConstantRow0x{sourceRow:X2}=" +
                    "EDITOR_DIRECT_CODE_ROW_UNSUPPORTED");
                continue;
            }

            requiredRows.Add(sourceRow);
        }

        foreach (CodePixelConstantPatchPlan patchPlan in
                 codePixelConstantPatchPlans)
        {
            if (!patchPlan.IsDirectSourceResolved)
            {
                blockers.Add(
                    $"codePixelArg{patchPlan.ArgumentOrdinal}=" +
                    $"EDITOR_PATCH_{patchPlan.Status.ToString().ToUpperInvariant()}");
                continue;
            }
            if (!IsSupportedSourceRow(patchPlan.CodeIndex))
            {
                blockers.Add(
                    $"codeConstantRow0x{patchPlan.CodeIndex:X2}=" +
                    "EDITOR_DIRECT_CODE_ROW_UNSUPPORTED");
                continue;
            }
            if (IsPerInstanceStaticModelSourceRow(patchPlan.CodeIndex) || IsCloudVertexRow(patchPlan.CodeIndex))
            {
                blockers.Add(
                    $"codeConstantRow0x{patchPlan.CodeIndex:X2}=" +
                    "EDITOR_PER_INSTANCE_VERTEX_ROW_USED_BY_PIXEL_PROGRAM");
                continue;
            }

            requiredRows.Add(patchPlan.CodeIndex);
        }
    }

    internal static bool IsSupportedSourceRow(ushort sourceRow) =>
        IsSceneLightSourceRow(sourceRow) || IsDrawSourceRow(sourceRow) ||
        sourceRow == FrameDirectCodeConstants.GameTimeRowIndex ||
        sourceRow == FrameDirectCodeConstants.ModelLightingSamplerRowIndex ||
        sourceRow == FrameDirectCodeConstants.MaterialColorRowIndex ||
        sourceRow == (ushort)MaterialConstantSource.OutdoorFeatherParameters || IsFogSourceRow(sourceRow);
    internal static bool IsSunShadowProjectionSourceRow(ushort sourceRow) => sourceRow is FrameDirectCodeConstants.SunShadowSwitchPartitionRowIndex or FrameDirectCodeConstants.SunShadowMapScaleRowIndex;
    internal static bool IsStaticModelBaseLightingCoordsSourceRow(ushort sourceRow) => sourceRow == FrameDirectCodeConstants.StaticModelBaseLightingCoordsRowIndex;
    internal static bool IsStaticModelLightProbeAmbientSourceRow(ushort sourceRow) => sourceRow == FrameDirectCodeConstants.StaticModelLightProbeAmbientRowIndex;
    internal static bool IsClipSpaceLookupSourceRow(ushort sourceRow) => sourceRow is FrameDirectCodeConstants.ClipSpaceLookupScaleRowIndex or FrameDirectCodeConstants.ClipSpaceLookupOffsetRowIndex;
    internal static bool IsZNearSourceRow(ushort sourceRow) => sourceRow == FrameDirectCodeConstants.ZNearRowIndex;
    internal static bool IsDynamicSceneLightSourceRow(ushort sourceRow) =>
        sourceRow == FrameDirectCodeConstants.DirectionalLightDirectionRowIndex ||
        sourceRow is FrameDirectCodeConstants.LightSpotFactorsRowIndex or
            FrameDirectCodeConstants.LightFalloffPlacementRowIndex;
    internal static bool IsPerInstanceStaticModelSourceRow(ushort sourceRow) => IsStaticModelBaseLightingCoordsSourceRow(sourceRow) || IsStaticModelLightProbeAmbientSourceRow(sourceRow);
    internal static bool IsRuntimeOwnedSourceRow(ushort sourceRow) =>
        IsDynamicSceneLightSourceRow(sourceRow) || IsDrawSourceRow(sourceRow);

    internal static bool IsDrawSourceRow(ushort sourceRow) =>
        IsSunShadowProjectionSourceRow(sourceRow) || IsPerInstanceStaticModelSourceRow(sourceRow) ||
        IsClipSpaceLookupSourceRow(sourceRow) || IsZNearSourceRow(sourceRow) ||
        sourceRow == (ushort)MaterialConstantSource.ParticleCloudColor || IsCloudVertexRow(sourceRow);

    internal static bool IsCloudVertexRow(ushort sourceRow) =>
        sourceRow is >= (ushort)MaterialConstantSource.ParticleCloudMatrix0 and
            <= (ushort)MaterialConstantSource.ParticleCloudSparkColor2;

    internal static bool IsSceneLightSourceRow(ushort sourceRow) =>
        sourceRow is >= (ushort)MaterialConstantSource.LightPosition and
            <= (ushort)MaterialConstantSource.LightFalloffPlacement;
    internal static bool IsFogSourceRow(ushort sourceRow) => sourceRow is >= FrameDirectCodeConstants.FogRowIndex and <= FrameDirectCodeConstants.SunFogDirectionRowIndex;
}
