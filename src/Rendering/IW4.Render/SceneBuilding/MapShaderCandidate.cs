using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Techniques;

namespace IW4.Render.SceneBuilding;

// A candidate can be superseded by pass selection or a later scene revision.
internal readonly record struct MapShaderCandidate(
    MapShaderEnvironment Environment,
    ShaderExecutionContract Execution,
    RenderState State,
    MapRenderEditorDepthPrepassPlan? Depth,
    byte Light,
    bool World);
