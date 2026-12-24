using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxSpawnEvent(
    float Age, Vector3 Origin, Vector3 Direction, bool Impact);
