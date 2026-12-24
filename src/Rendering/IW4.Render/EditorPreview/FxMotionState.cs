using System.Numerics;

namespace IW4.Render.EditorPreview;

internal struct FxMotionState(Vector3 origin)
{
    internal float Age;
    internal Vector3 Position = origin;
    internal Vector3 VelocityOffset;
    internal bool Resting;
    internal bool Dead;
    internal byte EmissionFraction;
    internal uint EmissionSequence;
}
