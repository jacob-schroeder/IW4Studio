using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Render.Geometry;
using IW4.Render.Geometry.XModel;

namespace IW4.Render.SceneBuilding;

internal sealed record PreparedModelSource(
    StaticModelPlacement Placement,
    XModelAsset Model,
    IReadOnlyList<XModelLodGeometry> LodGeometries,
    byte PrimaryLightIndex,
    byte ReflectionProbeIndex,
    Vector4 Ambient,
    Vector4 LightingCoordinates,
    GfxStaticModelDrawInst? StaticDraw)
{
    internal MapRenderStaticModelInstance CreateInstance(int objectIndex, int surfaceIndex, MaterialAsset? material) =>
        CreateInstance(Placement, Model, objectIndex, surfaceIndex, material, PrimaryLightIndex,
            ReflectionProbeIndex, Ambient, LightingCoordinates, StaticDraw);

    internal static MapRenderStaticModelInstance CreateInstance(
        StaticModelPlacement placement, XModelAsset model, int objectIndex, int surfaceIndex,
        MaterialAsset? material, byte primaryLightIndex, byte reflectionProbeIndex,
        Vector4 ambient, Vector4 lightingCoordinates, GfxStaticModelDrawInst? staticDraw) =>
        new(placement.Row0, placement.Row1, placement.Row2, objectIndex, surfaceIndex,
            model.Name ?? $"smodel_{objectIndex}", material?.Info.Name ?? string.Empty,
            material?.CameraRegion ?? (GfxCameraRegionType)byte.MaxValue, primaryLightIndex)
        {
            ReflectionProbeIndex = reflectionProbeIndex,
            LightProbeAmbient = ambient,
            BaseLightingCoords = lightingCoordinates,
            AuthoredLightingIdentity = staticDraw is { } draw
                ? new MapRenderStaticModelLightingIdentity(draw.LightingHandle, draw.GroundLighting, draw.Flags)
                : null
        };
}
