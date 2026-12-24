using IW4.Game.Assets.Material;

namespace IW4.Render.Scheduling;

/// <summary>
/// Static authored-region rules that are independent from current-frame DPVS
/// membership. Dynamic region-zero page selection remains owned by
/// <see cref="MapRenderStaticModelReceiverVisibilityState"/>.
/// </summary>
public static class MapRenderStaticModelReceiverRouting
{
    public static bool IsNativeOpaquePage(
        MapRenderStaticModelReceiverPage page) =>
        (byte)page is
            (byte)MapRenderStaticModelReceiverPage.StaticModelRigidPage2 or
            (byte)MapRenderStaticModelReceiverPage
                .StaticModelRigidNoSunShadowPage3;

    /// <summary>
    /// Returns whether an authored material can ever be submitted through the
    /// requested opaque static receiver page. Region zero may dynamically use
    /// either page; authored region four always uses native page three.
    /// Regions one, two, three, and five have other or unresolved owners and
    /// fail closed here.
    /// </summary>
    public static bool CanPrepareAuthoredRegion(
        MapRenderStaticModelReceiverPage page,
        GfxCameraRegionType cameraRegion) => (byte)page switch
    {
        (byte)MapRenderStaticModelReceiverPage.StaticModelRigidPage2 =>
            cameraRegion == GfxCameraRegionType.LitOpaque,
        (byte)MapRenderStaticModelReceiverPage
            .StaticModelRigidNoSunShadowPage3 =>
            cameraRegion is GfxCameraRegionType.LitOpaque or
                GfxCameraRegionType.LightMapOpaque,
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    };
}
