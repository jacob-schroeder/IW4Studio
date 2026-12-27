using System.Numerics;
using IW4.Game.Assets.ColMap;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// Draw positions and ClipMap vertices are quantized independently. Use the
// centroid only for lookup, then check all three corners in winding order.
internal sealed class TerrainCollisionRecovery
{
    private readonly MapSurfaceVertex[] _vertices;
    private readonly int[] _indices;
    private readonly bool[] _used;
    private readonly Dictionary<Vector3, List<int>> _cells = [];

    internal TerrainCollisionRecovery(ClipMapAsset clip)
    {
        if (clip.TriIndices.Count != checked(clip.TriCount * 3))
            throw new InvalidDataException("Invalid collision triangle indices.");
        _vertices = clip.Verts.Select(point => new MapSurfaceVertex(
            new Vector3(point.X, point.Y, point.Z), Vector2.Zero, Vector2.Zero, Vector4.One)).ToArray();
        _indices = new int[clip.TriIndices.Count];
        _used = new bool[clip.TriCount];
        for (int i = 0; i < _used.Length; i++)
        {
            int start = 3 * i;
            for (int j = 0; j < 3; j++)
            {
                int index = clip.TriIndices[start + (3 - j) % 3];
                if (index >= _vertices.Length || !BrushGeometry.IsFinite(_vertices[index].Position))
                    throw new InvalidDataException($"Invalid vertex on collision triangle {i}.");
                _indices[start + j] = index;
            }
            var cell = Vector3.Round((Corner(i, 0) + Corner(i, 1) + Corner(i, 2)) / 3);
            if (!_cells.TryGetValue(cell, out var bucket)) _cells.Add(cell, bucket = []);
            bucket.Add(i);
        }
    }

    internal bool Match(Vector3 a, Vector3 b, Vector3 c)
    {
        int triangle = FindTriangle(a, b, c);
        if (triangle < 0) return false;
        _used[triangle] = true;
        return true;
    }

    internal bool MatchOppositeDiagonal(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        // A convex planar cell can be split either way without changing its
        // collision surface. A bent cell must keep the separate ClipMap mesh.
        Vector3 normal = Vector3.Cross(b - a, c - a);
        if (Math.Abs(BrushGeometry.Dot(normal, d - a)) > BrushGeometry.PointTolerance * normal.Length())
            return false;
        int first = FindTriangle(a, b, d);
        if (first < 0) return false;
        int second = FindTriangle(b, c, d);
        if (second < 0 || first == second) return false;
        _used[first] = _used[second] = true;
        return true;
    }

    private int FindTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 center = (a + b + c) / 3;
        var padding = new Vector3(BrushGeometry.PlaneTolerance);
        Vector3 min = Vector3.Round(center - padding), max = Vector3.Round(center + padding);
        for (int x = 0; x <= max.X - min.X; x++)
        for (int y = 0; y <= max.Y - min.Y; y++)
        for (int z = 0; z <= max.Z - min.Z; z++)
        {
            if (!_cells.TryGetValue(min + new Vector3(x, y, z), out var bucket)) continue;
            foreach (int triangle in bucket)
            {
                if (_used[triangle]) continue;
                for (int j = 0; j < 3; j++)
                {
                    if (!SamePoint(a, Corner(triangle, j)) || !SamePoint(b, Corner(triangle, j + 1)) ||
                        !SamePoint(c, Corner(triangle, j + 2))) continue;
                    return triangle;
                }
            }
        }
        return -1;
    }

    internal void AppendUnmatched(MapDocument map, Action<string> warning)
    {
        int count = _used.Count(used => !used);
        if (count == 0) return;
        MapMeshRecovery.AppendCollision(map, map.World, _vertices, _indices, _used);
        warning($"Kept {count} unmatched collision triangles as caulk meshes on the hidden collision layer.");
    }

    private Vector3 Corner(int triangle, int index) => _vertices[_indices[3 * triangle + index % 3]].Position;

    private static bool SamePoint(Vector3 a, Vector3 b) =>
        Vector3.DistanceSquared(a, b) <= BrushGeometry.PointTolerance * BrushGeometry.PointTolerance;
}
