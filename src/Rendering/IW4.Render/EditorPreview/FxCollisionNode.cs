using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxCollisionNode(
    Vector3 Min, Vector3 Max, int Start, int Count, int Left, int Right);
