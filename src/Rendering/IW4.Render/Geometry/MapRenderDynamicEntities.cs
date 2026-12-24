using IW4.Render.Geometry.Shadows;

namespace IW4.Render.Geometry;

internal sealed record MapRenderDynamicEntities(
    IReadOnlyList<MapRenderDynamicEntity> Entities,
    IReadOnlyList<MapRenderInstancedTexturedBatch> Models,
    IReadOnlyDictionary<int, List<int>> Brushes,
    IReadOnlyList<MapRenderDynamicShadowBatch> Casters,
    byte[] LightingTiles);
