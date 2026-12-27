using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// Cancel directed triangle edges. Unpaired edges must trace each collision
// polygon edge once; splitting at existing vertices permits T-junctions.
internal static class BrushFaceCoverage
{
    internal static bool CoversFace(MapPolygon polygon, MapSurfaceBatch batch,
        IReadOnlyList<int> triangles)
    {
        var open = new HashSet<(Vector3 From, Vector3 To)>();
        foreach (int triangle in triangles)
        for (int corner = 0; corner < 3; corner++)
        {
            Vector3 from = batch.Corner(triangle, corner).Position;
            Vector3 to = batch.Corner(triangle, (corner + 1) % 3).Position;
            if (!AddEdge(open, from, to)) return false;
        }
        if (!BoundaryMatches(polygon, open) &&
            (open.Count == 0 || !SplitEdges(polygon, open, out var split) || !BoundaryMatches(polygon, split)))
            return false;
        return AreaMatches(polygon, batch, triangles);
    }

    private static bool AddEdge(HashSet<(Vector3 From, Vector3 To)> open, Vector3 from, Vector3 to) =>
        open.Remove((to, from)) || open.Add((from, to));

    private static bool BoundaryMatches(MapPolygon polygon, HashSet<(Vector3 From, Vector3 To)> open)
    {
        if (open.Count == 0) return false;
        var intervals = new List<(double Start, double End)>[polygon.Vertices.Length];
        foreach (var edge in open)
        {
            bool found = false;
            for (int i = 0; i < polygon.Vertices.Length; i++)
            {
                Vector3 start = polygon.Vertices[i], side = polygon.Vertices[(i + 1) % polygon.Vertices.Length] - start;
                double lengthSquared = BrushGeometry.Dot(side, side);
                if (lengthSquared <= 0) return false;
                double from = BrushGeometry.Dot(edge.From - start, side) / lengthSquared;
                double to = BrushGeometry.Dot(edge.To - start, side) / lengthSquared;
                double tolerance = BrushGeometry.PointTolerance / Math.Sqrt(lengthSquared);
                if (from < -tolerance || to > 1 + tolerance || to <= from ||
                    DistanceToLine(edge.From, start, side, from) > BrushGeometry.PointTolerance ||
                    DistanceToLine(edge.To, start, side, to) > BrushGeometry.PointTolerance) continue;
                double clippedFrom = Math.Clamp(from, 0, 1), clippedTo = Math.Clamp(to, 0, 1);
                if (clippedTo <= clippedFrom) continue;
                (intervals[i] ??= []).Add((clippedFrom, clippedTo));
                found = true;
                break;
            }
            if (!found) return false;
        }
        for (int i = 0; i < intervals.Length; i++)
        {
            var side = intervals[i];
            if (side is null) return false;
            side.Sort(static (a, b) => a.Start.CompareTo(b.Start));
            double length = Vector3.Distance(polygon.Vertices[i], polygon.Vertices[(i + 1) % polygon.Vertices.Length]);
            double endpointTolerance = Math.Min(0.01, BrushGeometry.PointTolerance / length);
            if (side[0].Start > endpointTolerance || side[^1].End < 1 - endpointTolerance) return false;
            double end = side[0].End;
            for (int j = 1; j < side.Count; j++)
            {
                if (Math.Abs(side[j].Start - end) > 0.000001) return false;
                end = side[j].End;
            }
        }
        return true;
    }

    private static double DistanceToLine(Vector3 point, Vector3 start, Vector3 side, double position)
    {
        double x = point.X - start.X - position * side.X;
        double y = point.Y - start.Y - position * side.Y;
        double z = point.Z - start.Z - position * side.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    private static bool AreaMatches(MapPolygon polygon, MapSurfaceBatch batch,
        IReadOnlyList<int> triangles)
    {
        var (s, t) = Axes(polygon.Face.Normal);
        Vector3 origin = polygon.Vertices[0];
        double outlineArea = 0, triangleArea = 0, perimeter = 0;
        for (int i = 0; i < polygon.Vertices.Length; i++)
        {
            Vector3 a = polygon.Vertices[i], b = polygon.Vertices[(i + 1) % polygon.Vertices.Length];
            outlineArea += Cross2(a, b, origin, s, t);
            perimeter += Vector3.Distance(a, b);
        }
        foreach (int triangle in triangles)
        {
            Vector3 a = batch.Corner(triangle, 0).Position;
            Vector3 b = batch.Corner(triangle, 1).Position;
            Vector3 c = batch.Corner(triangle, 2).Position;
            triangleArea += Cross2(a, b, origin, s, t) + Cross2(b, c, origin, s, t) +
                Cross2(c, a, origin, s, t);
        }
        return Math.Abs(triangleArea - outlineArea) <=
            Math.Max(Math.Abs(outlineArea) * 0.00001, perimeter * BrushGeometry.PointTolerance * 2);
    }

    private static double Cross2(Vector3 a, Vector3 b, Vector3 origin, int s, int t) =>
        ((double)a[s] - origin[s]) * ((double)b[t] - origin[t]) -
        ((double)a[t] - origin[t]) * ((double)b[s] - origin[s]);

    private static (int S, int T) Axes(Vector3 normal)
    {
        Vector3 absolute = Vector3.Abs(normal);
        return absolute.Z >= absolute.X && absolute.Z >= absolute.Y ? (0, 1) :
            absolute.X >= absolute.Y ? (1, 2) : (0, 2);
    }

    private static bool SplitEdges(MapPolygon polygon, HashSet<(Vector3 From, Vector3 To)> open,
        out HashSet<(Vector3 From, Vector3 To)> split)
    {
        split = [];
        var (s, t) = Axes(polygon.Face.Normal);
        var points = new HashSet<Vector3>();
        foreach (var edge in open) { points.Add(edge.From); points.Add(edge.To); }
        foreach (Vector3 point in polygon.Vertices) points.Add(point);
        double minS = double.PositiveInfinity, minT = double.PositiveInfinity;
        double maxS = double.NegativeInfinity, maxT = double.NegativeInfinity;
        foreach (Vector3 point in points)
        {
            minS = Math.Min(minS, point[s]); maxS = Math.Max(maxS, point[s]);
            minT = Math.Min(minT, point[t]); maxT = Math.Max(maxT, point[t]);
        }
        double width = Math.Max((maxS - minS) / Math.Sqrt(points.Count), BrushGeometry.PointTolerance * 2);
        double height = Math.Max((maxT - minT) / Math.Sqrt(points.Count), BrushGeometry.PointTolerance * 2);
        var grid = new Dictionary<(int X, int Y), List<Vector3>>();
        foreach (Vector3 point in points)
        {
            var key = (Cell(point[s], minS, width), Cell(point[t], minT, height));
            if (!grid.TryGetValue(key, out var bucket)) grid[key] = bucket = [];
            bucket.Add(point);
        }
        var cuts = new List<(double Position, Vector3 Point)>();
        foreach (var edge in open)
        {
            cuts.Clear();
            cuts.Add((0, edge.From));
            cuts.Add((1, edge.To));
            double a = edge.From[s], b = edge.To[s], ay = edge.From[t], by = edge.To[t];
            double lower = Math.Min(a, b), upper = Math.Max(a, b);
            int first = Cell(lower - BrushGeometry.PointTolerance, minS, width);
            int last = Cell(upper + BrushGeometry.PointTolerance, minS, width);
            for (int x = first; x <= last; x++)
            {
                double left = Math.Clamp(minS + x * width, lower, upper);
                double right = Math.Clamp(minS + (x + 1) * width, lower, upper);
                double y0 = a == b ? Math.Min(ay, by) : ay + (by - ay) * (left - a) / (b - a);
                double y1 = a == b ? Math.Max(ay, by) : ay + (by - ay) * (right - a) / (b - a);
                int bottom = Cell(Math.Min(y0, y1) - BrushGeometry.PointTolerance, minT, height);
                int top = Cell(Math.Max(y0, y1) + BrushGeometry.PointTolerance, minT, height);
                for (int y = bottom; y <= top; y++)
                {
                    if (!grid.TryGetValue((x, y), out var bucket)) continue;
                    foreach (Vector3 point in bucket)
                        if (OnSegment(point, edge.From, edge.To, out double position))
                            cuts.Add((position, point));
                }
            }
            cuts.Sort(static (a, b) => a.Position.CompareTo(b.Position));
            for (int i = 1; i < cuts.Count; i++)
            {
                Vector3 from = cuts[i - 1].Point, to = cuts[i].Point;
                if (Vector3.DistanceSquared(from, to) < 1e-8f || !AddEdge(split, from, to)) return false;
            }
        }
        return true;
    }

    private static int Cell(double value, double origin, double size) =>
        (int)Math.Floor((value - origin) / size);

    private static bool OnSegment(Vector3 point, Vector3 from, Vector3 to, out double position)
    {
        Vector3 side = to - from;
        double lengthSquared = BrushGeometry.Dot(side, side);
        position = BrushGeometry.Dot(point - from, side) / lengthSquared;
        if (position <= 0.0000001 || position >= 0.9999999) return false;
        return DistanceToLine(point, from, side, position) <= BrushGeometry.PointTolerance;
    }
}
