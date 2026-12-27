using System.Numerics;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// A render shell can supply the missing shape of a decorative brush. Join
// across material seams by position, but require one projection per final face.
internal static class MeshBrushRecovery
{
    internal static void Recover(MapEntity owner, IReadOnlyList<MapSurfaceBatch> batches)
    {
        var triangles = batches.Where(batch => !MaterialSource.IsEditorOnlyMaterial(batch.Material, null))
            .SelectMany(BrushSurfaceTriangle.Candidates).ToArray();
        int[] neighbors = FindNeighbors(triangles);
        var visited = new bool[triangles.Length];
        var component = new List<int>();
        for (int seed = 0; seed < triangles.Length; seed++)
        {
            if (visited[seed]) continue;
            component.Clear();
            Visit(seed);
            for (int i = 0; i < component.Count; i++)
            for (int side = 0; side < 3; side++)
            {
                int adjacent = neighbors[component[i] * 3 + side];
                if (adjacent >= 0 && !visited[adjacent]) Visit(adjacent);
            }

            if (component.Count < 4) continue;
            var brush = Reconstruct(triangles, neighbors, component);
            if (brush is null) continue;
            // Collision is recovered independently from ClipMap. Newly inferred
            // solids must never block movement through a visual-only surface.
            BrushContents.Set(brush, BrushKind.NonColliding);
            owner.Brushes.Add(brush);
            foreach (int index in component)
            {
                var triangle = triangles[index];
                triangle.Batch.Used[triangle.Index] = true;
            }
        }

        void Visit(int index)
        {
            visited[index] = true;
            component.Add(index);
        }
    }

    private static int[] FindNeighbors(BrushSurfaceTriangle[] triangles)
    {
        int[] neighbors = new int[triangles.Length * 3];
        Array.Fill(neighbors, -1);
        var edges = new Dictionary<(Vector3, Vector3), int>(neighbors.Length);
        for (int i = 0; i < triangles.Length; i++)
        for (int side = 0; side < 3; side++)
        {
            var key = (triangles[i].Point(side), triangles[i].Point(side + 1));
            if (!edges.TryAdd(key, i * 3 + side)) edges[key] = -1;
        }
        foreach (var ((a, b), edge) in edges)
        {
            if (edge < 0 || !edges.TryGetValue((b, a), out int reverse) || reverse < edge) continue;
            var left = triangles[edge / 3];
            var right = triangles[reverse / 3];
            // Concave creases and coincident back faces cannot belong to the same convex solid.
            if (Vector3.Dot(left.Normal, right.Normal) <= -0.9999f ||
                BrushGeometry.Dot(left.Normal, right.Point(reverse % 3 + 2) - a) > BrushGeometry.PointTolerance ||
                BrushGeometry.Dot(right.Normal, left.Point(edge % 3 + 2) - b) > BrushGeometry.PointTolerance) continue;
            neighbors[edge] = reverse / 3;
            neighbors[reverse] = edge / 3;
        }
        return neighbors;
    }

    private static MapBrush? Reconstruct(BrushSurfaceTriangle[] triangles, int[] neighbors, List<int> component)
    {
        // Use the widest triangles for stable planes. Many small triangles can
        // describe one face, but a highly faceted hull is better left as a patch.
        const int maximumPlanes = 64;
        var brush = new MapBrush();
        var groups = new List<(Vector3 Normal, MapSurfaceBatch Batch, List<int> Triangles)>();
        foreach (int index in component.OrderByDescending(i => triangles[i].Area))
        {
            var triangle = triangles[index];
            int face = 0;
            while (face < groups.Count && !triangle.OnPlane(groups[face].Normal, brush.Faces[face].A)) face++;
            if (face == groups.Count)
            {
                if (face == maximumPlanes) return null;
                brush.Faces.Add(new MapFace
                {
                    A = triangle.Point(0), B = triangle.Point(2), C = triangle.Point(1),
                    Material = triangle.Batch.Material
                });
                groups.Add((brush.Faces[face].Normal, triangle.Batch, [triangle.Index]));
            }
            else
            {
                if (groups[face].Batch != triangle.Batch) return null;
                groups[face].Triangles.Add(triangle.Index);
            }
        }
        if (groups.Count < 2) return null;
        if (groups.Count == 2 || !CloseBoundaries(brush, triangles, neighbors, component))
        {
            brush.Faces.RemoveRange(groups.Count, brush.Faces.Count - groups.Count);
            if (!CloseBox(brush, triangles, component)) return null;
        }
        try { BrushGeometry.Validate(brush); }
        catch (ArgumentException) { return null; }

        var polygons = brush.GetPolygons();
        for (int i = 0; i < groups.Count; i++)
        {
            var (_, batch, source) = groups[i];
            if (!BrushFaceMatcher.TryFitFace(polygons[i], batch, source, out string projection))
                return null;
            polygons[i].Face.Projection = projection;
        }
        return brush;
    }

    // A beam with adjacent sides culled no longer has a planar rim. Two
    // perpendicular faces can still measure all three dimensions. Every
    // inferred plane must touch an observed edge, and every visible face
    // must subsequently cover its entire reconstructed polygon.
    private static bool CloseBox(MapBrush brush, BrushSurfaceTriangle[] triangles, List<int> component)
    {
        if (brush.Faces.Count > 5) return false;
        Vector3 x = brush.Faces[0].Normal;
        Vector3 y = brush.Faces.Select(face => face.Normal).FirstOrDefault(n => Math.Abs(Vector3.Dot(n, x)) < 0.001f);
        if (y == Vector3.Zero) return false;
        Vector3 z = Vector3.Normalize(Vector3.Cross(x, y));
        y = Vector3.Cross(z, x);
        Vector3[] axes = [x, -x, y, -y, z, -z];
        Span<bool> present = stackalloc bool[6];
        present.Clear();
        foreach (var face in brush.Faces)
        {
            Vector3 normal = face.Normal;
            int side = Array.FindIndex(axes, axis => Vector3.Dot(axis, normal) > 0.99999f);
            if (side < 0 || present[side]) return false;
            present[side] = true;
        }

        for (int i = 0; i < axes.Length; i++)
        {
            if (present[i]) continue;
            Vector3 normal = axes[i];
            Vector3 anchor = triangles[component[0]].Point(0);
            foreach (int index in component)
            for (int corner = 0; corner < 3; corner++)
            {
                Vector3 point = triangles[index].Point(corner);
                if (BrushGeometry.Dot(point - anchor, normal) > 0) anchor = point;
            }
            if (!component.Any(index => triangles[index].HasEdgeOnPlane(normal, anchor))) return false;
            brush.Faces.Add(BrushHullRecovery.CreateFace(anchor, normal, CaulkMaterial.Name));
        }
        return true;
    }

    private static bool CloseBoundaries(MapBrush brush, BrushSurfaceTriangle[] triangles, int[] neighbors,
        List<int> component)
    {
        // A culled end of a beam leaves a closed planar rim. Only cap a measured
        // rim, never extrude a patch by an arbitrary thickness.
        var boundary = new Dictionary<Vector3, Vector3>();
        foreach (int index in component)
        for (int side = 0; side < 3; side++)
        {
            if (neighbors[index * 3 + side] >= 0) continue;
            var triangle = triangles[index];
            if (!boundary.TryAdd(triangle.Point(side), triangle.Point(side + 1))) return false;
        }

        Vector3? firstCap = null;
        var rim = new List<Vector3>();
        while (boundary.Count > 0)
        {
            rim.Clear();
            Vector3 start = boundary.First().Key;
            Vector3 point = start;
            do
            {
                rim.Add(point);
                if (!boundary.Remove(point, out var next)) return false;
                point = next;
            } while (point != start);
            if (rim.Count < 3) return false;
            var cap = FitCap(rim);
            if (cap is null || firstCap is { } normal && Vector3.Dot(normal, cap.Normal) > -0.9999f) return false;
            if (firstCap.HasValue && boundary.Count != 0) return false;
            firstCap = cap.Normal;
            brush.Faces.Add(cap);
        }
        return true;
    }

    private static MapFace? FitCap(List<Vector3> rim)
    {
        Vector3 a = rim[0];
        int opposite = 1;
        for (int i = 2; i < rim.Count; i++)
            if (Vector3.DistanceSquared(a, rim[i]) > Vector3.DistanceSquared(a, rim[opposite])) opposite = i;
        int third = 0;
        float largest = 0;
        for (int i = 1; i < rim.Count; i++)
        {
            float area = Vector3.Cross(rim[opposite] - a, rim[i] - a).LengthSquared();
            if (area <= largest) continue;
            largest = area;
            third = i;
        }
        if (third == 0) return null;
        // Brush plane points wind opposite to triangle indices. Using the rim
        // order here makes the cap face out of the shell.
        var face = new MapFace
        {
            A = a, B = rim[Math.Min(opposite, third)], C = rim[Math.Max(opposite, third)],
            Material = CaulkMaterial.Name
        };
        Vector3 normal = face.Normal;
        return rim.All(p => Math.Abs(BrushGeometry.Dot(normal, p - a)) <= BrushGeometry.PointTolerance)
            ? face : null;
    }
}
