using System.Numerics;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// Match the complete exposed area of a face to a single texture projection.
internal sealed class BrushFaceMatcher
{
    private readonly MapBrushRecovery _brushes;
    private readonly BrushFaceOcclusion _occlusion;
    private readonly (MapPolygon Polygon, Vector3 Min, Vector3 Max)[] _faces;
    private readonly List<(Vector3 Min, Vector3 Max, int First, int Last, int Left, int Right)> _nodes = [];
    private readonly HashSet<MapPolygon> _claimed = [];

    internal BrushFaceMatcher(MapEntity entity, MapBrushRecovery brushes)
    {
        _brushes = brushes;
        _occlusion = new BrushFaceOcclusion(entity.Brushes.Where(brush => brush.Faces.Any(brushes.HasVisibleMaterial)));
        var faces = new List<(MapPolygon Polygon, Vector3 Min, Vector3 Max)>();
        foreach (MapBrush brush in entity.Brushes)
        foreach (MapPolygon polygon in brush.GetPolygons())
        {
            if (polygon.Vertices.Length < 3 || !CaulkMaterial.IsCaulk(polygon.Face.Material) &&
                !brushes.SkyMaterials.Contains(polygon.Face.Material)) continue;
            Vector3 minimum = polygon.Vertices[0], maximum = minimum;
            foreach (Vector3 point in polygon.Vertices)
            {
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
            }
            faces.Add((polygon, minimum, maximum));
        }
        _faces = faces.ToArray();
        if (_faces.Length > 0) BuildNode(0, _faces.Length);
    }

    internal void Attach(MapSurfaceBatch batch)
    {
        if (_nodes.Count == 0) return;
        var matches = new Dictionary<MapPolygon, List<int>>();
        foreach (var triangle in BrushSurfaceTriangle.Candidates(batch))
        {
            Vector3 a = triangle.Point(0), b = triangle.Point(1), c = triangle.Point(2);
            MapPolygon? candidate = null;
            bool ambiguous = false;
            Vector3 center = a + (b - a) / 3 + (c - a) / 3;
            FindCandidate(0, center, triangle, ref candidate, ref ambiguous);
            if (ambiguous || candidate is null) continue;
            if (!matches.TryGetValue(candidate, out var triangles)) matches[candidate] = triangles = [];
            triangles.Add(triangle.Index);
        }

        foreach ((MapPolygon polygon, List<int> triangles) in matches)
        {
            var occlusion = _brushes.MatchesMaterial(polygon.Face, batch.Material) ? _occlusion : null;
            if (!TryFitFace(polygon, batch, triangles, out string projection, occlusion)) continue;
            polygon.Face.Projection = projection;
            polygon.Face.Material = batch.Material;
            _claimed.Add(polygon);
            foreach (int triangle in triangles) batch.Used[triangle] = true;
        }
    }

    // Also checks newly inferred faces before any source triangles are consumed.
    internal static bool TryFitFace(MapPolygon polygon, MapSurfaceBatch batch,
        IReadOnlyList<int> triangles, out string projection, BrushFaceOcclusion? occlusion = null)
    {
        projection = "";
        if (triangles.Count == 0 || polygon.Vertices.Length < 3) return false;
        Vector3 normal = polygon.Face.Normal;
        MapSurfaceVertex anchor = batch.Corner(triangles[0], 0), farthest = anchor;
        double largestDistance = 0;
        foreach (int triangle in triangles)
        {
            var a = batch.Corner(triangle, 0);
            var b = batch.Corner(triangle, 1);
            var c = batch.Corner(triangle, 2);
            Vector3 cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (cross.LengthSquared() <= 1e-8f ||
                !ContainsTriangle(polygon, a.Position, b.Position, c.Position, Vector3.Normalize(cross)))
                return false;
            UpdateFarthest(anchor, a, ref farthest, ref largestDistance);
            UpdateFarthest(anchor, b, ref farthest, ref largestDistance);
            UpdateFarthest(anchor, c, ref farthest, ref largestDistance);
        }
        if (!BrushFaceCoverage.CoversFace(polygon, batch, triangles) &&
            (occlusion is null || !occlusion.CoversRemainder(polygon, batch, triangles))) return false;

        MapSurfaceVertex third = anchor;
        double largestArea = 0;
        foreach (int triangle in triangles)
        for (int corner = 0; corner < 3; corner++)
        {
            var vertex = batch.Corner(triangle, corner);
            double area = Math.Abs(BrushGeometry.Dot(normal,
                Vector3.Cross(farthest.Position - anchor.Position, vertex.Position - anchor.Position)));
            if (area <= largestArea) continue;
            largestArea = area;
            third = vertex;
        }
        if (largestArea <= 1e-8) return false;
        Vector3[] positions = [anchor.Position, farthest.Position, third.Position];
        Vector2[] coordinates = [anchor.Texture, farthest.Texture, third.Texture];
        try
        {
            var fitted = SurfaceProjection.Parse(polygon.Face.Projection)
                .FitCoordinates(normal, positions, coordinates);
            var mapping = fitted.GetMapping(normal);
            foreach (int triangle in triangles)
            for (int corner = 0; corner < 3; corner++)
            {
                var vertex = batch.Corner(triangle, corner);
                if (!SurfaceProjection.MatchesCoordinates(mapping, vertex.Position, vertex.Texture)) return false;
            }
            projection = fitted.Format();
            return true;
        }
        catch (ArgumentException)
        {
            // UV seams and singular mappings need independent mesh vertices.
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void UpdateFarthest(MapSurfaceVertex anchor, MapSurfaceVertex vertex,
        ref MapSurfaceVertex farthest, ref double largestDistance)
    {
        Vector3 difference = vertex.Position - anchor.Position;
        double distance = BrushGeometry.Dot(difference, difference);
        if (distance <= largestDistance) return;
        largestDistance = distance;
        farthest = vertex;
    }

    private int BuildNode(int first, int last)
    {
        Vector3 minimum = _faces[first].Min, maximum = _faces[first].Max;
        for (int i = first + 1; i < last; i++)
        {
            minimum = Vector3.Min(minimum, _faces[i].Min);
            maximum = Vector3.Max(maximum, _faces[i].Max);
        }
        int nodeIndex = _nodes.Count;
        _nodes.Add((minimum, maximum, first, last, -1, -1));
        if (last - first <= 8) return nodeIndex;
        Vector3 extent = maximum - minimum;
        int axis = extent.Z >= extent.X && extent.Z >= extent.Y ? 2 :
            extent.Y >= extent.X ? 1 : 0;
        Array.Sort(_faces, first, last - first, Comparer<(MapPolygon Polygon, Vector3 Min, Vector3 Max)>
            .Create((a, b) => ((double)a.Min[axis] + a.Max[axis])
                .CompareTo((double)b.Min[axis] + b.Max[axis])));
        int middle = first + (last - first) / 2;
        int left = BuildNode(first, middle), right = BuildNode(middle, last);
        _nodes[nodeIndex] = (minimum, maximum, first, last, left, right);
        return nodeIndex;
    }

    private void FindCandidate(int index, Vector3 center, BrushSurfaceTriangle triangle,
        ref MapPolygon? candidate, ref bool ambiguous)
    {
        var node = _nodes[index];
        if (!InBounds(center, node.Min, node.Max)) return;
        if (node.Left >= 0)
        {
            FindCandidate(node.Left, center, triangle, ref candidate, ref ambiguous);
            FindCandidate(node.Right, center, triangle, ref candidate, ref ambiguous);
            return;
        }
        for (int i = node.First; i < node.Last; i++)
        {
            var entry = _faces[i];
            if (!InBounds(center, entry.Min, entry.Max) || _claimed.Contains(entry.Polygon)) continue;
            string faceMaterial = entry.Polygon.Face.Material;
            if (_brushes.SkyMaterials.Contains(triangle.Batch.Material)
                    ? faceMaterial != triangle.Batch.Material : !CaulkMaterial.IsCaulk(faceMaterial)) continue;
            if (!ContainsTriangle(entry.Polygon, triangle.Point(0), triangle.Point(1), triangle.Point(2), triangle.Normal)) continue;
            if (candidate is not null)
            {
                // Coplanar hulls can overlap. Prefer a unique ClipMap material
                // match, but never resolve a tie by traversal order.
                bool priorMatches = _brushes.MatchesMaterial(candidate.Face, triangle.Batch.Material);
                bool currentMatches = _brushes.MatchesMaterial(entry.Polygon.Face, triangle.Batch.Material);
                if (priorMatches == currentMatches) { ambiguous = true; continue; }
                if (priorMatches) continue;
                ambiguous = false;
            }
            candidate = entry.Polygon;
        }
    }

    private static bool InBounds(Vector3 point, Vector3 minimum, Vector3 maximum) =>
        point.X >= minimum.X - BrushGeometry.PointTolerance && point.X <= maximum.X + BrushGeometry.PointTolerance &&
        point.Y >= minimum.Y - BrushGeometry.PointTolerance && point.Y <= maximum.Y + BrushGeometry.PointTolerance &&
        point.Z >= minimum.Z - BrushGeometry.PointTolerance && point.Z <= maximum.Z + BrushGeometry.PointTolerance;

    private static bool ContainsTriangle(MapPolygon polygon, Vector3 a, Vector3 b, Vector3 c,
        Vector3 triangleNormal)
    {
        Vector3 normal = polygon.Face.Normal;
        if (Vector3.Dot(triangleNormal, normal) < 0.9999f) return false;
        double distance = BrushGeometry.Dot(normal, polygon.Vertices[0]);
        return ContainsPoint(polygon, a, normal, distance) &&
            ContainsPoint(polygon, b, normal, distance) &&
            ContainsPoint(polygon, c, normal, distance);
    }

    private static bool ContainsPoint(MapPolygon polygon, Vector3 point, Vector3 normal, double distance)
    {
        if (Math.Abs(BrushGeometry.Dot(normal, point) - distance) > BrushGeometry.PlaneTolerance)
            return false;
        Vector3[] outline = polygon.Vertices;
        for (int i = 0; i < outline.Length; i++)
        {
            Vector3 edge = outline[(i + 1) % outline.Length] - outline[i];
            double signed = BrushGeometry.Dot(normal, Vector3.Cross(edge, point - outline[i]));
            if (signed < -edge.Length() * BrushGeometry.PointTolerance) return false;
        }
        return true;
    }
}
