using System.Numerics;
using IW4.Render.EditorPreview;

namespace IW4.Render.SceneBuilding;

internal sealed record MapFxPlacement(
    int SourceIndex,
    Vector3 Origin,
    Matrix4x4 Orientation,
    double DelayMilliseconds,
    Vector3 RootLighting,
    FxSpritePreview Definition)
{
    internal bool AttachedToMuzzle { get; init; }

    internal MapFxLighting? Lighting { get; init; }

    internal string? SoundAlias { get; init; }
}
