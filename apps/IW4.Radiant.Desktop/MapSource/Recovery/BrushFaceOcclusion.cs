using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// The stock compiler can cut the part of a face buried in another brush.
// Only solids with native surface evidence from the same entity are eligible.
internal sealed class BrushFaceOcclusion(IEnumerable<MapBrush> solids)
{
    private readonly MapBrush[] _solids = solids.ToArray();

    internal bool CoversRemainder(MapPolygon face, MapSurfaceBatch batch, IReadOnlyList<int> triangles)
    {
        Vector3 minimum = face.Vertices[0], maximum = minimum;
        foreach (Vector3 point in face.Vertices)
        {
            minimum = Vector3.Min(minimum, point);
            maximum = Vector3.Max(maximum, point);
        }

        var covers = new List<IReadOnlyList<Vector3>>();
        Vector3 normal = face.Face.Normal;
        Vector3 origin = face.Vertices[0];
        foreach (var brush in _solids)
        {
            var (min, max) = brush.GetBounds();
            if (min.X > maximum.X || min.Y > maximum.Y || min.Z > maximum.Z ||
                max.X < minimum.X || max.Y < minimum.Y || max.Z < minimum.Z) continue;
            if (brush.Faces.Contains(face.Face) || !brush.GetPolygons().Any(polygon =>
                polygon.Vertices.Any(p => BrushGeometry.Dot(p - origin, normal) > BrushGeometry.PlaneTolerance))) continue;

            // Intersect the actual hull with the face plane. Bounds alone would
            // fill holes at angled cuts or where a bevel meets a wall.
            var section = new List<Vector3>(face.Vertices);
            foreach (MapFace side in brush.Faces)
            {
                Vector3 n = side.Normal;
                section = BrushHullRecovery.Clip(section, new BrushHullPlane(n, BrushGeometry.Dot(n, side.A), side.Material));
                if (section.Count < 3) break;
            }
            if (section.Count >= 3) covers.Add(section);
        }
        if (covers.Count == 0) return false;
        foreach (int triangle in triangles)
            covers.Add([batch.Corner(triangle, 0).Position, batch.Corner(triangle, 1).Position,
                batch.Corner(triangle, 2).Position]);
        return PlanarCoverage.Covers(face, covers);
    }
}
