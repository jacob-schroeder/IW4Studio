using IW4.Render.EditorPreview;
using IW4.Render.Lighting;
using IW4.Render.Textures;

namespace IW4.Render.SceneBuilding;

internal sealed record MapFxScene(
    int RegistrationCount,
    int VisualRecordCount,
    int LoopSoundRecordCount,
    IReadOnlyList<MapFxPlacement> Placements,
    FxCollisionWorld? Collision,
    XModelRenderScene Materials,
    IReadOnlySet<string> LitMaterials,
    PinnedModelLightingTiles LightingTiles,
    IReadOnlyList<string> Diagnostics)
{
    internal Texture? LightAttenuation { get; init; }
}
