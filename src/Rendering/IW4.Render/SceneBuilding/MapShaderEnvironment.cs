using IW4.Render.EditorPreview;
using IW4.Render.Execution.Fog;
using IW4.Render.Lighting;
using IW4.Render.Scheduling.Lighting;

namespace IW4.Render.SceneBuilding;

internal sealed record MapShaderEnvironment(
    MapRenderActiveFogState? Fog,
    MapRenderEditorPreviewLightingPlan? Lighting,
    MapRenderEditorPreviewVisionResolution? Vision,
    MapRenderWorldEvent20SceneLightFrameInput? Lights,
    OutdoorLookup? Outdoor);
