using System.Numerics;
using System.Runtime.CompilerServices;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Transforms;

namespace IW4.Render.WebGpu.Maps;

// One submission owns the depth writes and these lookup rows. A zero
// direction or light index leaves the receiver on its baked visibility.
internal struct MapShadowFrame
{
    private Matrix4x4 _sunLookup;
    private Vector4 _direction;
    private Vector4 _switchPartition;
    private Vector4 _scale;
    private InlineArray4<Matrix4x4> _spotLookup;
    private Vector4 _spotIndices;
    internal Vector4 SpotFade;

    internal void SetSun(MapRenderWorldDpvsSunShadowFullProjectionState projection, Vector3 direction)
    {
        _sunLookup = RenderCoordinateConverter.RenderToGameMatrix * projection.ShadowLookupMatrix;
        _direction = new Vector4(RenderCoordinateConverter.GameToRenderPosition(direction), 0);
        _switchPartition = projection.CodeConstants.SwitchPartition;
        _scale = projection.CodeConstants.ShadowMapScale;
    }

    internal void SetSpot(MapRenderSpotShadowAtlasEntry entry)
    {
        int slot = entry.AtlasSlot;
        _spotLookup[slot] = RenderCoordinateConverter.RenderToGameMatrix * entry.ShadowLookupMatrix;
        _spotIndices[slot] = entry.SceneLightIndex;
        SpotFade[slot] = entry.Fade;
    }
}
