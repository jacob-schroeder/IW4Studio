using System.Numerics;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxCollisionHit(float Fraction, Vector3 Normal, bool StartSolid);
