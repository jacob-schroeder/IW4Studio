using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxCollisionPrimitive(
    FxCollisionKind Kind, int Index, uint Contents, Vector3 Min, Vector3 Max);
