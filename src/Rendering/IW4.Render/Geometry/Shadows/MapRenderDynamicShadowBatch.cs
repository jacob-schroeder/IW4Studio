using IW4.Render.Scheduling.Shadows;
using IW4.Render.Textures;

namespace IW4.Render.Geometry.Shadows;

internal sealed record MapRenderDynamicShadowBatch(
    MapRenderSunShadowCasterMaterialPlan Material,
    MapRenderSunShadowCasterGeometry Geometry,
    Texture? CutoutTexture,
    int LodIndex,
    int[] EntityIndices);
