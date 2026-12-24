using IW4.Render.Geometry;

namespace IW4.Render.SceneBuilding.Batching;

internal sealed record MapRenderStaticModelRunPlan(
    IReadOnlyList<MapRenderInstancedTexturedBatch> Batches,
    int SourceBatchCount,
    int SourceDrawGroupCount,
    int SelectedInstanceRowCount,
    int RunCount,
    int LargestRunInstanceCount);
