using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxCloudFrame(
    Quaternion Rotation, Vector4 Placement, Vector2 Radius, Vector3 Velocity, Vector4 Color);
