using IW4.Game.Assets.Material;

namespace IW4.Render.Scheduling;

/// <summary>
/// The two PS3 draw-method pages used by normal-camera opaque rigid static
/// models. Numeric page ownership retains the PS3 values. The surface-type
/// names follow the matching IW4 symbols.
/// </summary>
public enum MapRenderStaticModelReceiverPage : byte
{
    StaticModelRigidPage2 = (byte)GfxDrawSurfSurfaceType.StaticModelRigid,
    StaticModelRigidNoSunShadowPage3 =
        (byte)GfxDrawSurfSurfaceType.StaticModelRigidNoSunShadow
}
