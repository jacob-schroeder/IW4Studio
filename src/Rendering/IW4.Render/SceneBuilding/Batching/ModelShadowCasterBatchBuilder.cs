using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Render.Geometry.Shadows;
using IW4.Render.Geometry.XModel;
using IW4.Render.Materials;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Textures;

namespace IW4.Render.SceneBuilding.Batching;

internal sealed class ModelShadowCasterBatchBuilder(
    XModelAsset model,
    XModelLodGeometry lod,
    int surfaceOffset,
    MapRenderSunShadowStaticMaterialEligibility eligibility,
    MapRenderSunShadowCasterMaterialPlan material,
    MapRenderSunShadowCasterGeometry geometry,
    UvRoute? cutoutUvRoute,
    Texture? cutoutTexture)
{
    private readonly int _materialSurface = lod.MaterialSurfaceStart + surfaceOffset;
    private readonly List<MapRenderSunShadowStaticCasterInstance> _instances = [];
    private readonly List<int> _entities = [];

    internal void Add(PreparedModelSource source, int index, MaterialAsset surfaceMaterial)
    {
        if (source.StaticDraw is not { } draw)
        {
            _entities.Add(index);
            return;
        }

        _instances.Add(new MapRenderSunShadowStaticCasterInstance(
            source.CreateInstance(index, _materialSurface, surfaceMaterial),
            source.Placement.Origin, draw.Placement.Scale, draw.CullDist));
    }

    internal MapRenderStaticSunShadowCasterBatch BuildStatic() =>
        new(model, lod.Lod, lod.LodIndex, lod.ModelSurfs.Surfaces[surfaceOffset],
            surfaceOffset, _materialSurface, eligibility, material, geometry,
            cutoutUvRoute, cutoutTexture, _instances);

    internal MapRenderDynamicShadowBatch BuildDynamic() =>
        new(material, geometry, cutoutTexture, lod.LodIndex, _entities.ToArray());
}
