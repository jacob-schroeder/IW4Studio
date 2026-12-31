using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal readonly record struct LightmapChartSide(Vector3 Normal, Vector2 Start, Vector2 End, byte Page);
