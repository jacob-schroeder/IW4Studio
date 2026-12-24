using IW4.Render.Execution;
using IW4.Render.Materials;

namespace IW4.Render.SceneBuilding;

internal sealed record StaticMaterialExecution(
    IReadOnlyList<MaterialColorLayer> ColorLayers,
    IReadOnlyList<MapRenderWorldMaterialSamplerBinding> Samplers,
    ShaderExecutionContract Color,
    ShaderExecutionContract? Depth);
