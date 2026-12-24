using System.Numerics;

namespace IW4.Render.Geometry;

internal readonly record struct StaticModelPlacement(
    Vector3 Origin,
    Vector3 Axis0,
    Vector3 Axis1,
    Vector3 Axis2)
{
    internal Vector3 Rotate(Vector3 value) =>
        Axis0 * value.X + Axis1 * value.Y + Axis2 * value.Z;

    // XSurface positions are local game coordinates. Both camera and
    // shadow draws consume these same three rows in viewer coordinates.
    internal Vector4 Row0 => new(Axis0.X, Axis1.X, Axis2.X, Origin.X);
    internal Vector4 Row1 => new(Axis0.Z, Axis1.Z, Axis2.Z, Origin.Z);
    internal Vector4 Row2 => new(-Axis0.Y, -Axis1.Y, -Axis2.Y, -Origin.Y);
}
