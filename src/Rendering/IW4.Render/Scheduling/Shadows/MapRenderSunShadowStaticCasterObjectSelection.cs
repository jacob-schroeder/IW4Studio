using System.Numerics;
using IW4.Game.Assets.XModel;
using IW4.Render.Scheduling.StaticModels;

namespace IW4.Render.Scheduling.Shadows;

internal static class MapRenderSunShadowStaticCasterObjectSelection
{
    internal static bool IsBeyondCullDistance(
        float cameraDistance,
        ushort cullDistance)
    {
        return cullDistance != 0 &&
            MapRenderStaticModelLodSelector.IsBeyondCullDistance(
                cullDistance,
                cameraDistance,
                viewDistanceScale: 1f);
    }

    internal static bool TrySelectLod(
        XModelAsset model,
        Vector3 nativeCameraOrigin,
        Vector3 gameOrigin,
        float placementScale,
        ushort cullDistance,
        out int selectedLod)
    {
        selectedLod = MapRenderStaticModelLodSelector.CulledLodIndex;
        float cameraDistance = Vector3.Distance(
            nativeCameraOrigin, gameOrigin);
        if (IsBeyondCullDistance(cameraDistance, cullDistance))
        {
            return false;
        }

        return MapRenderStaticModelLodSelector.TrySelectForCameraDistance(
            model,
            cameraDistance,
            placementScale,
            nearViewScale: 1f,
            farViewScale: 1f,
            out selectedLod);
    }
}
