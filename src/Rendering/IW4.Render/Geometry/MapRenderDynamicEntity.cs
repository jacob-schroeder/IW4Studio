using IW4.Game.Assets.XModel;

namespace IW4.Render.Geometry;

// A linked pose in the loaded scene. The fastfile's writable visibility
// arrays are cleared until the game links each entity (TU1.14 0x368C60).
internal readonly record struct MapRenderDynamicEntity(
    StaticModelPlacement Placement,
    RenderBounds GameBounds,
    XModelAsset? Model,
    uint[] PrimaryLightBits)
{
    internal StaticModelPlacement CameraPlacement { get; init; } = Placement;

    internal bool LinkedTo(int lightIndex) =>
        (uint)(lightIndex >> 5) < (uint)PrimaryLightBits.Length &&
        (PrimaryLightBits[lightIndex >> 5] & (1u << (lightIndex & 31))) != 0;
}
