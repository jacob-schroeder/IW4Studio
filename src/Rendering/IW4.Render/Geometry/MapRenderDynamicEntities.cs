using IW4.Render.Geometry.Shadows;
using IW4.Render.Lighting;

namespace IW4.Render.Geometry;

internal sealed record MapRenderDynamicEntities(
    IReadOnlyList<MapRenderDynamicEntity> Entities,
    IReadOnlyList<MapRenderInstancedTexturedBatch> Models,
    IReadOnlyDictionary<int, List<int>> Brushes,
    IReadOnlyList<MapRenderDynamicShadowBatch> Casters,
    PinnedModelLightingTiles LightingTiles);
