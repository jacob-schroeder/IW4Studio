using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal readonly record struct ShoreEdge(string Material, Vector3 A, Vector3 B, LightmapChartSide Chart)
{
    internal float Length => Vector3.Distance(A, B);
    internal float At(Vector3 point) =>
        Math.Clamp(Vector3.Dot(point - A, B - A) / (B - A).LengthSquared(), 0, 1);
}
