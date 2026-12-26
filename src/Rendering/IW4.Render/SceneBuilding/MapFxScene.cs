using IW4.Render.Collision;
using IW4.Render.Lighting;

namespace IW4.Render.SceneBuilding;

internal sealed record MapFxScene(
    int RegistrationCount,
    int VisualRecordCount,
    int LoopSoundRecordCount,
    IReadOnlyList<MapFxPlacement> Placements,
    IReadOnlyList<MapSoundSource> LoopSounds,
    MapCollisionWorld? Collision,
    XModelRenderScene Materials,
    IReadOnlySet<string> LitMaterials,
    PinnedModelLightingTiles LightingTiles,
    IReadOnlyList<string> Diagnostics)
{
    internal IReadOnlyList<MapFxPlacement> SoundPlacements { get; init; } = [];
}
