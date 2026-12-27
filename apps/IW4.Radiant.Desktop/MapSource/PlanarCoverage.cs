using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource;

internal static class PlanarCoverage
{
    // Project in local coordinates to preserve precision on distant sky and detail brushes.
    internal static bool Covers(MapPolygon face, IEnumerable<IReadOnlyList<Vector3>> covers)
    {
        var (u, v) = PlaneAxes(face.Face.Normal);
        Vector3 origin = face.Vertices[0];
        return IsFullyCovered(Project(face.Vertices), covers.Select(Project).ToList());

        List<Vector2> Project(IReadOnlyList<Vector3> points)
        {
            var projected = new List<Vector2>(points.Count);
            foreach (Vector3 point in points)
            {
                Vector3 local = point - origin;
                projected.Add(new((float)BrushGeometry.Dot(local, u), (float)BrushGeometry.Dot(local, v)));
            }
            return CounterClockwise(projected);
        }
    }

    private static (Vector3 U, Vector3 V) PlaneAxes(Vector3 normal)
    {
        Vector3 reference = MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 u = Vector3.Normalize(Vector3.Cross(reference, normal));
        return (u, Vector3.Cross(normal, u));
    }

    private static List<Vector2> CounterClockwise(List<Vector2> polygon)
    {
        if (SignedArea(polygon) < 0) polygon.Reverse();
        return polygon;
    }

    private static bool IsFullyCovered(List<Vector2> target, IReadOnlyList<List<Vector2>> covers)
    {
        double targetArea = Math.Abs(SignedArea(target));
        if (target.Count < 3 || targetArea <= 0) return false;
        double tolerance = Math.Max(0.000001, targetArea * 0.0000001);
        List<List<Vector2>> remaining = [target];
        foreach (List<Vector2> cover in covers)
        {
            if (cover.Count < 3 || Math.Abs(SignedArea(cover)) <= tolerance) continue;
            remaining = remaining.SelectMany(piece => Subtract(piece, cover, tolerance))
                .Where(piece => Math.Abs(SignedArea(piece)) > tolerance).ToList();
            if (remaining.Count == 0) return true;
        }
        return remaining.Sum(piece => Math.Abs(SignedArea(piece))) <= tolerance;
    }

    private static IEnumerable<List<Vector2>> Subtract(List<Vector2> subject, List<Vector2> clip, double tolerance)
    {
        List<Vector2> inside = subject;
        for (int index = 0; index < clip.Count && inside.Count >= 3; index++)
        {
            Vector2 a = clip[index], b = clip[(index + 1) % clip.Count];
            List<Vector2> outside = ClipHalfPlane(inside, a, b, keepInside: false);
            if (outside.Count >= 3 && Math.Abs(SignedArea(outside)) > tolerance) yield return outside;
            inside = ClipHalfPlane(inside, a, b, keepInside: true);
        }
    }

    private static List<Vector2> ClipHalfPlane(IReadOnlyList<Vector2> polygon, Vector2 a, Vector2 b, bool keepInside)
    {
        const double boundary = -0.00001;
        var result = new List<Vector2>();
        if (polygon.Count == 0) return result;
        Vector2 edge = b - a;
        double edgeLength = edge.Length();
        if (edgeLength <= 0) return result;
        double Distance(Vector2 point) => ((double)edge.X * (point.Y - a.Y) - (double)edge.Y * (point.X - a.X)) / edgeLength;
        bool Keep(double distance) => keepInside ? distance >= boundary : distance <= boundary;
        Vector2 previous = polygon[^1];
        double previousDistance = Distance(previous);
        bool previousKept = Keep(previousDistance);
        foreach (Vector2 current in polygon)
        {
            double currentDistance = Distance(current);
            bool currentKept = Keep(currentDistance);
            if (currentKept != previousKept)
            {
                double denominator = currentDistance - previousDistance;
                double amount = denominator == 0 ? 0 : (boundary - previousDistance) / denominator;
                result.Add(previous + (current - previous) * (float)Math.Clamp(amount, 0, 1));
            }
            if (currentKept) result.Add(current);
            previous = current;
            previousDistance = currentDistance;
            previousKept = currentKept;
        }
        return result;
    }

    private static double SignedArea(IReadOnlyList<Vector2> polygon)
    {
        double area = 0;
        for (int index = 0; index < polygon.Count; index++)
        {
            Vector2 a = polygon[index], b = polygon[(index + 1) % polygon.Count];
            area += (double)a.X * b.Y - (double)a.Y * b.X;
        }
        return area / 2;
    }
}
