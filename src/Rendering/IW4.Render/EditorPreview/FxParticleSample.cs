using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxParticleSample(
    Vector3 Center, Matrix4x4 Orientation, Vector4 Color, Vector2 Size, float Rotation, float Scale);
