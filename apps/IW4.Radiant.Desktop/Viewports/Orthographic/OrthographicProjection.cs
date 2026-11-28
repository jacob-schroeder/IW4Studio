using System.Numerics;
using Avalonia;
using Vector = Avalonia.Vector;

namespace IW4.Radiant.Desktop.Viewports.Orthographic;

internal sealed class OrthographicProjection
{
    private double _centerX;
    private double _centerY;
    private double _zoom = 0.8;

    internal OrthoPlane Plane { get; private set; }
    internal Size Size { get; set; }
    internal double Zoom => _zoom;
    internal event Action? Navigated;
    private double MinimumZoom => Math.Max(1, Math.Min(Size.Width, Size.Height) - 112) / 262144;

    internal void SetPlane(OrthoPlane plane)
    {
        Plane = plane;
        _centerX = _centerY = 0;
    }

    internal void Reset()
    {
        _centerX = _centerY = 0;
        _zoom = 0.8;
    }

    internal void Pan(Vector delta)
    {
        _centerX -= delta.X / _zoom;
        _centerY += delta.Y / _zoom;
        Navigated?.Invoke();
    }

    internal void ZoomAt(Point position, double wheelDelta)
    {
        double beforeX = (position.X - Size.Width / 2) / _zoom;
        double beforeY = (Size.Height / 2 - position.Y) / _zoom;
        _zoom = Math.Clamp(_zoom * Math.Exp(wheelDelta * 0.16), MinimumZoom, 256);
        _centerX += beforeX - (position.X - Size.Width / 2) / _zoom;
        _centerY += beforeY - (Size.Height / 2 - position.Y) / _zoom;
        Navigated?.Invoke();
    }

    internal void Frame(Vector3 minimum, Vector3 maximum)
    {
        Vector2 min = Project(minimum), max = Project(maximum);
        _centerX = ((double)min.X + max.X) / 2;
        _centerY = ((double)min.Y + max.Y) / 2;
        _zoom = Math.Clamp(Math.Min(Math.Max(1, Size.Width - 112) / Math.Max(64, max.X - min.X),
            Math.Max(1, Size.Height - 112) / Math.Max(64, max.Y - min.Y)), MinimumZoom, 64);
    }

    internal Vector2 Project(Vector3 point) => Plane switch
    {
        OrthoPlane.Top => new(point.X, point.Y), OrthoPlane.Front => new(point.X, point.Z), _ => new(point.Y, point.Z)
    };
    internal Vector3 Unproject(Vector2 point, float missing) => Plane switch
    {
        OrthoPlane.Top => new(point.X, point.Y, missing), OrthoPlane.Front => new(point.X, missing, point.Y), _ => new(missing, point.X, point.Y)
    };
    internal float MissingAxis(Vector3 point) => Plane switch
    {
        OrthoPlane.Top => point.Z, OrthoPlane.Front => point.Y, _ => point.X
    };
    internal Point ToScreen(Vector3 point) => ToScreen(Project(point));
    internal Point ToScreen(Vector2 point) => new(Size.Width / 2 + (point.X - _centerX) * _zoom,
        Size.Height / 2 - (point.Y - _centerY) * _zoom);
    internal Vector2 ToWorld(Point point) => new((float)((point.X - Size.Width / 2) / _zoom + _centerX),
        (float)((Size.Height / 2 - point.Y) / _zoom + _centerY));
    internal Rect ScreenBounds(Vector3 min, Vector3 max) => OrthographicGeometry.Rectangle(ToScreen(min), ToScreen(max));
}
