using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal readonly record struct BrushEdgeSegment(float From, float To, LightmapChartSide Side)
{
    internal Vector2 At(float coordinate) =>
        Vector2.Lerp(Side.Start, Side.End, (coordinate - From) / (To - From));

    internal LightmapChartSide Slice(float lo, float hi) => new(Side.Normal, At(lo), At(hi), Side.Page);
}
