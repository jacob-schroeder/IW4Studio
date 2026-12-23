using System.Numerics;
using Avalonia;

namespace IW4.Studio.Desktop.Editors;

internal sealed class ViewportProjection
{
    private double _sin;
    private double _cos;
    private Vector3 _eye;

    internal ViewportProjection() => OrbitDegrees = 349;

    internal Vector3 Center { get; set; }
    internal double UnitsPerPixel { get; private set; } = 1;
    internal Vector3 Light { get; private set; }

    internal double OrbitDegrees
    {
        get;
        set
        {
            field = value % 360;
            double yaw = field * Math.PI / 180;
            (_sin, _cos) = Math.SinCos(yaw);

            // The mesh rasterizer uses single precision for depth and lighting.
            var (sin, cos) = MathF.SinCos((float)yaw);
            _eye = Vector3.Normalize(new Vector3(cos + sin, cos - sin, 1 / 0.92f));
            Vector3 right = Vector3.Normalize(new Vector3(cos - sin, -sin - cos, 0));
            Light = Vector3.Normalize(_eye * 0.45f + Vector3.UnitZ - right * 0.6f);
        }
    }

    internal void FitScale(Vector3 min, Vector3 max, Size bounds, bool symmetric)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int x = 0; x < 2; x++)
        for (int y = 0; y < 2; y++)
        for (int z = 0; z < 2; z++)
        {
            Vector3 corner = new(x == 0 ? min.X : max.X, y == 0 ? min.Y : max.Y, z == 0 ? min.Z : max.Z);
            Point projected = ProjectUnscaled(corner);
            minX = Math.Min(minX, projected.X);
            maxX = Math.Max(maxX, projected.X);
            minY = Math.Min(minY, projected.Y);
            maxY = Math.Max(maxY, projected.Y);
        }

        double width = symmetric ? 2 * Math.Max(Math.Abs(minX), Math.Abs(maxX)) : maxX - minX;
        double height = symmetric ? 2 * Math.Max(Math.Abs(minY), Math.Abs(maxY)) : maxY - minY;
        UnitsPerPixel = Math.Max(0.001, Math.Max(
            width / Math.Max(1, bounds.Width * 0.82),
            height / Math.Max(1, bounds.Height * 0.76)));
    }

    private Point ProjectUnscaled(Vector3 point)
    {
        Vector3 offset = point - Center;
        double x = offset.X * _cos - offset.Y * _sin;
        double y = offset.X * _sin + offset.Y * _cos;
        return new Point((x - y) * 0.866, (x + y) * 0.5 - offset.Z * 0.92);
    }

    internal Point Project(Vector3 point, Size bounds)
    {
        Point offset = ProjectUnscaled(point);
        return new Point(bounds.Width * 0.5 + offset.X / UnitsPerPixel,
            bounds.Height * 0.52 + offset.Y / UnitsPerPixel);
    }

    internal Vector3 ProjectVertex(Vector3 world, Size bounds, double scale)
    {
        Point point = Project(world, bounds);
        return new Vector3((float)(point.X * scale), (float)(point.Y * scale), Vector3.Dot(world - Center, _eye));
    }
}
