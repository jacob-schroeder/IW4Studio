using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.ComWorld;
using IW4.Render.Execution;
using IW4.Render.Lighting;
using IW4.Render.Execution.Fog;
using IW4.Render.Scheduling.Lighting;
using IW4.Render.SceneBuilding;
using IW4.Render.Shaders;
using static IW4.Render.Execution.TranslatedProgramDirectCodeConstantRows;

namespace IW4.Render.EditorPreview;

/// <summary>
/// Resolves the direct CodeVertex and actually-used CodePixel rows that an
/// EditorPreview translated program may consume from the selected fog-enable
/// branch and, when enabled, one explicit active fog state. The source
/// source-template rows are initialized first, then the selected R_SetFrameFog
/// branch writes are overlaid in native order.
/// </summary>
public static class
    TranslatedProgramDirectCodeConstantPlanner
{
    public const string ProducerIdentity =
        "EDITOR_PREVIEW_PS3_SOURCE_INITIALIZATION_GAME_TIME_THEN_FOG_TEMPLATE_THEN_ACTIVE_R_SET_FRAME_FOG_AND_DIRECTIONAL_SCENE_LIGHT";

    public const string DisabledProducerIdentity =
        "EDITOR_PREVIEW_PS3_SOURCE_INITIALIZATION_GAME_TIME_THEN_FOG_TEMPLATE_THEN_DISABLED_R_SET_FRAME_FOG_AND_DIRECTIONAL_SCENE_LIGHT";

    public const string ActiveFogMissingBlocker =
        "editorActiveFog=EDITOR_ACTIVE_FOG_STATE_MISSING";

    public const string DirectionalSunMissingBlocker =
        "editorDirectionalSun=EDITOR_DIRECTIONAL_SCENE_LIGHT_STATE_MISSING";

    public const string SceneLightFrameMissingBlocker =
        "editorSceneLights=EDITOR_EVENT20_SCENE_LIGHT_FRAME_MISSING";

    public const string SceneLightSentinelBlocker =
        "editorSceneLightIndex=EDITOR_EVENT20_SENTINEL_DOES_NOT_WRITE_REQUIRED_ROWS";

    public static
        TranslatedProgramDirectCodeConstantPlanBuildResult
        TryPlan(
            IReadOnlyList<ShaderConstantDestination>
                constantDestinations,
            IReadOnlyList<CodePixelConstantPatchPlan>
                codePixelConstantPatchPlans,
            bool fogRenderingEnabled,
            MapRenderActiveFogState? activeFog,
            MapRenderEditorPreviewLightingPlan? directionalSun,
            MapRenderEditorPreviewPrimaryLightVisionState? primaryLight = null,
            int? sceneLightIndex = null,
            MapRenderWorldEvent20SceneLightFrameInput? sceneLightFrame = null)
    {
        ArgumentNullException.ThrowIfNull(constantDestinations);
        ArgumentNullException.ThrowIfNull(codePixelConstantPatchPlans);
        string producerIdentity = fogRenderingEnabled
            ? ProducerIdentity
            : DisabledProducerIdentity;

        CollectRequirements(
            constantDestinations,
            codePixelConstantPatchPlans,
            out SortedSet<ushort> requiredRows,
            out SortedSet<string> blockers);
        if (requiredRows.Count == 0)
        {
            return blockers.Count == 0
                ? new(
                    new TranslatedProgramDirectCodeConstantPlan(
                        producerIdentity,
                        []),
                    [])
                : new(null, Array.AsReadOnly(blockers.ToArray()));
        }

        bool requiresFog = requiredRows.Any(IsFogSourceRow);
        if (requiresFog && fogRenderingEnabled && activeFog is null)
        {
            blockers.Add(ActiveFogMissingBlocker);
            return new(null, Array.AsReadOnly(blockers.ToArray()));
        }

        bool requiresSceneLight = requiredRows.Any(IsSceneLightSourceRow);
        MapRenderWorldEvent20SceneLight? selectedSceneLight = null;
        if (requiresSceneLight && sceneLightIndex.HasValue)
        {
            int index = sceneLightIndex.Value;
            if (index == 0)
            {
                if (requiredRows.Any(row => row != 0x05))
                {
                    blockers.Add(SceneLightSentinelBlocker);
                    return new(
                        null,
                        Array.AsReadOnly(blockers.ToArray()));
                }
            }
            else if (sceneLightFrame is null)
            {
                blockers.Add(SceneLightFrameMissingBlocker);
                return new(null, Array.AsReadOnly(blockers.ToArray()));
            }
            else if ((uint)index >=
                     (uint)sceneLightFrame.SceneLightCount)
            {
                blockers.Add(
                    $"editorSceneLightIndex{index}=" +
                    "EDITOR_EVENT20_SCENE_LIGHT_INDEX_OUT_OF_RANGE");
                return new(null, Array.AsReadOnly(blockers.ToArray()));
            }
            else
            {
                selectedSceneLight = sceneLightFrame.GetSceneLight(index);
            }
        }
        bool useNonDirectionalSceneLight = selectedSceneLight is not null &&
            selectedSceneLight.Type !=
                MapRenderEditorPreviewLightingPlanner.DirectionalLightType;
        bool useSpotSceneLight = selectedSceneLight?.Type ==
            GfxLightType.Spot;

        bool requiresDirectionalSun = requiresSceneLight &&
            selectedSceneLight is null &&
            sceneLightIndex != 0;
        if (requiresDirectionalSun &&
            directionalSun?.HasDirectionalSun != true)
        {
            blockers.Add(DirectionalSunMissingBlocker);
            return new(null, Array.AsReadOnly(blockers.ToArray()));
        }

        Dictionary<ushort, DirectCodeConstantRow>
            availableRows =
                FrameDirectCodeConstants
                    .ProduceSourceInitializationRows()
                .Append(
                    FrameDirectCodeConstants.ProduceGameTime(0f))
                .Append(
                    ModelLightingAtlasDirectCodeConstantProducer
                        .ProduceSamplerRow())
                .Append(new DirectCodeConstantRow(
                    (int)MaterialConstantSource.OutdoorFeatherParameters,
                    // default_mp.elf 0x354248 loads the registered default
                    // 1.0f from TOC cell 0x72CD60.
                    new ShaderConstantValue(1f, 1f, 1f, 1f)))
                .Concat(
                    FrameDirectCodeConstants
                        .ProduceFogTemplateRows())
                .ToDictionary(row => checked((ushort)row.SourceRowIndex));
        if (selectedSceneLight is not null)
        {
            int selectedSceneLightIndex = sceneLightIndex!.Value;
            IReadOnlyList<DirectCodeConstantRow> sceneRows;
            try
            {
                sceneRows =
                    MapRenderWorldEvent20SceneLightDirectCodeConstantProducer
                        .ProduceRows(
                            sceneLightFrame!,
                            selectedSceneLightIndex,
                            sceneLightFrame!.EyeOffset);
            }
            catch (InvalidOperationException exception)
            {
                blockers.Add(
                    $"editorSceneLightIndex{selectedSceneLightIndex}=" +
                    $"EDITOR_EVENT20_SCENE_LIGHT_VALUE_INVALID:{exception.Message}");
                return new(null, Array.AsReadOnly(blockers.ToArray()));
            }
            foreach (DirectCodeConstantRow sceneRow in sceneRows)
            {
                availableRows[checked((ushort)sceneRow.SourceRowIndex)] =
                    sceneRow;
            }
        }
        else if (requiresDirectionalSun)
        {
            foreach (DirectCodeConstantRow sunRow in
                    MapRenderEditorDirectCodeConstantProducers.ProduceDirectionalSunRows(
                         directionalSun!,
                         primaryLight))
            {
                availableRows[checked((ushort)sunRow.SourceRowIndex)] =
                    sunRow;
            }
        }
        if (requiresFog)
        {
            IReadOnlyList<DirectCodeConstantRow>
                fogRows = fogRenderingEnabled
                    ? FrameDirectCodeConstants.ProduceFogRows(
                        fogRenderingEnabled: true,
                        activeFog!)
                    : FrameDirectCodeConstants
                        .ProduceDisabledFogRows();
            foreach (DirectCodeConstantRow fogRow in
                     fogRows)
            {
                availableRows[checked((ushort)fogRow.SourceRowIndex)] =
                    fogRow;
            }
        }

        var resolvedRows = new List<
            DirectCodeConstantRow>(requiredRows.Count);
        foreach (ushort requiredRow in requiredRows)
        {
            if (IsDrawSourceRow(requiredRow)) continue;
            if (useNonDirectionalSceneLight && requiredRow ==
                FrameDirectCodeConstants.DirectionalLightDirectionRowIndex)
            {
                // Position is eye-relative and follows the current camera.
                continue;
            }

            if (!availableRows.TryGetValue(
                    requiredRow,
                    out DirectCodeConstantRow? row))
            {
                blockers.Add(
                    $"codeConstantRow0x{requiredRow:X2}=" +
                    "EDITOR_DIRECT_CODE_ROW_VALUE_UNAVAILABLE");
                continue;
            }

            resolvedRows.Add(row);
        }

        if (blockers.Count != 0)
        {
            return new(
                null,
                Array.AsReadOnly(blockers.ToArray()));
        }

        var dynamicRows = requiredRows.Where(IsDrawSourceRow).ToHashSet();
        if (requiredRows.Contains(FrameDirectCodeConstants.GameTimeRowIndex))
            dynamicRows.Add(FrameDirectCodeConstants.GameTimeRowIndex);
        if (useNonDirectionalSceneLight && requiredRows.Contains(
                FrameDirectCodeConstants
                    .DirectionalLightDirectionRowIndex))
        {
            dynamicRows.Add(
                FrameDirectCodeConstants
                    .DirectionalLightDirectionRowIndex);
        }
        if (useSpotSceneLight)
        {
            if (requiredRows.Contains(
                    FrameDirectCodeConstants.LightSpotFactorsRowIndex))
            {
                dynamicRows.Add(
                    FrameDirectCodeConstants.LightSpotFactorsRowIndex);
            }
            if (requiredRows.Contains(
                    FrameDirectCodeConstants
                        .LightFalloffPlacementRowIndex))
            {
                dynamicRows.Add(
                    FrameDirectCodeConstants
                        .LightFalloffPlacementRowIndex);
            }
        }

        return new(
            new TranslatedProgramDirectCodeConstantPlan(
                producerIdentity,
                resolvedRows,
                dynamicRows.Count == 0 ? null : dynamicRows,
                useNonDirectionalSceneLight
                    ? sceneLightIndex
                    : null),
            []);
    }
}
