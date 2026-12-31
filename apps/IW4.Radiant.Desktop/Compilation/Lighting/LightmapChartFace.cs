using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal readonly record struct LightmapChartFace(string Material, Vector3[] Points, Vector3 Normal,
    Vector2[] UV, byte Page, byte Light);
