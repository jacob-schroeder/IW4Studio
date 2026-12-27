using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// A mesh cell is two source triangles. Source vertex indices remain distinct
// across UV, lightmap and color seams, so those seams bound recovered grids.
internal sealed class MapMeshRecovery(MapSurfaceVertex[] vertices, int[] indices, bool[] used, bool[] collision,
    IReadOnlyList<GfxLightmapArray> lightmaps)
{
    private const int MaxCellsPerAxis = 15;
    private readonly Dictionary<(int A, int B), MapRecoveryEdge> _triangleEdges = [];
    private MapTerrainQuad[] _quads = [];
    private int[] _neighbors = [];
    private int[] _neighborEdges = [];
    private bool[] _emitted = [];

    internal static void AppendCollision(MapDocument map, MapEntity owner, MapSurfaceVertex[] points,
        int[] corners, bool[] consumed)
    {
        const string layer = "Recovered collision";
        MapOrganization.SetLayerFlag(map, layer, "hidden", true);
        int start = owner.Terrains.Count;
        var colliding = new bool[consumed.Length];
        Array.Fill(colliding, true);
        new MapMeshRecovery(points, corners, consumed, colliding, []).AppendTo(owner, CaulkMaterial.Name, []);
        for (int i = start; i < owner.Terrains.Count; i++)
            MapOrganization.Assign(owner.Terrains[i], layer);
    }

    internal void AppendTo(MapEntity owner, string material, RecoveredTerrainLayer[] layers,
        TerrainCollisionRecovery? terrainCollision = null)
    {
        _quads = PairTriangles();
        // All batches have had first claim on exact triangle matches.
        if (terrainCollision is not null)
        {
            foreach (var cell in _quads)
                if (!collision[cell.First] && terrainCollision.MatchOppositeDiagonal(
                    vertices[cell.A].Position, vertices[cell.B].Position, vertices[cell.C].Position, vertices[cell.D].Position))
                    collision[cell.First] = collision[cell.Second] = true;
        }
        BuildQuadNeighbors();
        _emitted = new bool[_quads.Length];

        // Every quad can start a grid. Choose larger rectangles before they
        // are fragmented by a smaller grid encountered earlier in source order.
        var pending = new PriorityQueue<int, (int NegativeArea, int Quad)>();
        for (int i = 0; i < _quads.Length; i++)
        {
            var (_, width, height) = FindGrid(i);
            pending.Enqueue(i, (-width * height, i));
        }

        while (pending.TryDequeue(out int seed, out var priority))
        {
            if (_emitted[seed]) continue;
            var (rows, width, height) = FindGrid(seed);
            int area = width * height;
            if (area != -priority.NegativeArea)
            {
                pending.Enqueue(seed, (-area, seed));
                continue;
            }
            var grid = new int[(width + 1) * (height + 1)];
            Array.Fill(grid, -1);
            var flags = new int[grid.Length];
            bool hard = true;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (quadIndex, rotation) = rows[y][x];
                MapTerrainQuad quad = _quads[quadIndex];
                Put(grid, height + 1, x, y, quad.Corner(rotation));
                Put(grid, height + 1, x + 1, y, quad.Corner(rotation + 1));
                Put(grid, height + 1, x + 1, y + 1, quad.Corner(rotation + 2));
                Put(grid, height + 1, x, y + 1, quad.Corner(rotation + 3));
                flags[x * (height + 1) + y] = rotation & 1;
                hard &= IsHard(quad.First) && IsHard(quad.Second);
                _emitted[quadIndex] = true;
                used[quad.First] = used[quad.Second] = true;
            }
            AppendGrid(grid, flags, width + 1, height + 1, collision[_quads[rows[0][0].Quad].First], hard);
        }

        for (int i = 0; i < used.Length; i++)
        {
            if (used[i]) continue;
            // A repeated last corner encodes one original triangle in an iwmap mesh.
            int[] grid = [Corner(i, 0), Corner(i, 2), Corner(i, 1), Corner(i, 2)];
            AppendGrid(grid, new int[4], 2, 2, collision[i], IsHard(i));
            used[i] = true;
        }

        void AppendGrid(int[] grid, int[] flags, int width, int height, bool collides, bool hard)
        {
            var terrain = CreateTerrain(grid, flags, width, height, material, collides, hard);
            owner.Terrains.Add(terrain);
            if (layers.Length == 0) return;

            // The lm bN/mN programs use ATTR3.yzw as layer controls, not a
            // diffuse tint. iwmap carries one UV pair and paint mask per mesh.
            terrain.Material = layers[0].Material;
            Array.Fill(terrain.Colors, Vector4.One);
            MapOrganization.Assign(terrain, layers[0].EditorLayer);
            for (int slot = 1; slot < layers.Length; slot++)
            {
                var layer = layers[slot];
                var overlay = terrain.CreateOverlay(layer.Material);
                MapOrganization.Assign(overlay, layer.EditorLayer);
                for (int i = 0; i < grid.Length; i++)
                {
                    MapSurfaceVertex vertex = vertices[grid[i]];
                    overlay.TextureCoordinates[i] = vertex.OverlayTexture(layer.TextureOffset);
                    overlay.Colors[i].W = vertex.Color[slot];
                }
                owner.Terrains.Add(overlay);
            }
        }
    }

    private MapTerrainQuad[] PairTriangles()
    {
        _triangleEdges.Clear();
        for (int i = 0; i < used.Length; i++)
        {
            if (used[i]) continue;
            for (int edge = 0; edge < 3; edge++)
            {
                int a = Corner(i, edge), b = Corner(i, edge + 1);
                if (a == b) continue;
                AddEdge(_triangleEdges, a, b, i, edge);
            }
        }

        var candidates = new List<MapTerrainQuad>();
        foreach (var (edge, pair) in _triangleEdges)
        {
            if (pair.Second < 0 || pair.Invalid ||
                collision[pair.First] != collision[pair.Second]) continue;
            int first = pair.Forward ? pair.First : pair.Second;
            int second = pair.Forward ? pair.Second : pair.First;
            int firstEdge = pair.Forward ? pair.FirstEdge : pair.SecondEdge;
            int secondEdge = pair.Forward ? pair.SecondEdge : pair.FirstEdge;
            // The shared directed edge is the cell diagonal, not a perimeter edge.
            int a = edge.A, b = Corner(second, secondEdge + 2);
            int c = edge.B, d = Corner(first, firstEdge + 2);
            if (a == b || b == c || c == d || d == a || a == c || b == d ||
                !TryScore(a, b, c, d, out float score)) continue;
            candidates.Add(new MapTerrainQuad(a, b, c, d, first, second, score));
        }

        candidates.Sort(static (a, b) =>
        {
            int order = b.Score.CompareTo(a.Score);
            if (order != 0) return order;
            order = a.First.CompareTo(b.First);
            return order != 0 ? order : a.Second.CompareTo(b.Second);
        });
        var paired = new bool[used.Length];
        var result = new List<MapTerrainQuad>(candidates.Count);
        foreach (MapTerrainQuad quad in candidates)
        {
            if (paired[quad.First] || paired[quad.Second]) continue;
            paired[quad.First] = paired[quad.Second] = true;
            result.Add(quad);
        }
        return result.ToArray();
    }

    private bool TryScore(int a, int b, int c, int d, out float score)
    {
        Vector3 pa = vertices[a].Position, pb = vertices[b].Position;
        Vector3 pc = vertices[c].Position, pd = vertices[d].Position;
        Vector3 firstNormal = Vector3.Cross(pb - pa, pc - pa);
        Vector3 secondNormal = Vector3.Cross(pc - pa, pd - pa);
        float firstArea = firstNormal.Length(), secondArea = secondNormal.Length();
        score = 0;
        if (firstArea <= 1e-6f || secondArea <= 1e-6f ||
            Vector3.Dot(firstNormal, secondNormal) <= 0.5f * firstArea * secondArea) return false;
        Vector3 normal = firstNormal + secondNormal;
        float turn = normal.LengthSquared() * 1e-5f;
        if (Vector3.Dot(Vector3.Cross(pb - pa, pc - pb), normal) <= turn ||
            Vector3.Dot(Vector3.Cross(pc - pb, pd - pc), normal) <= turn ||
            Vector3.Dot(Vector3.Cross(pd - pc, pa - pd), normal) <= turn ||
            Vector3.Dot(Vector3.Cross(pa - pd, pb - pa), normal) <= turn) return false;

        float diagonal = Vector3.Distance(pa, pc);
        float side = MathF.Max(MathF.Max(Vector3.Distance(pa, pb), Vector3.Distance(pb, pc)),
            MathF.Max(Vector3.Distance(pc, pd), Vector3.Distance(pd, pa)));
        // Prefer regular cells. Oblique cuts at the end of a row can still
        // form valid convex cells because we retain the source diagonal.
        float centerError = Vector3.Distance(pa + pc, pb + pd) / (2 * diagonal);
        Vector2 ta = vertices[a].Texture, tb = vertices[b].Texture;
        Vector2 tc = vertices[c].Texture, td = vertices[d].Texture;
        float textureSpan = Vector2.Distance(ta, tc) + Vector2.Distance(tb, td);
        float textureError = textureSpan > 1e-6f
            ? Vector2.Distance(ta + tc, tb + td) / textureSpan : 0;
        score = diagonal / side - 1.5f * centerError - 0.25f * textureError +
            0.1f * Vector3.Dot(firstNormal, secondNormal) / (firstArea * secondArea);
        return true;
    }

    private void BuildQuadNeighbors()
    {
        _neighbors = new int[_quads.Length * 4];
        _neighborEdges = new int[_neighbors.Length];
        Array.Fill(_neighbors, -1);
        var edges = new Dictionary<(int A, int B), MapRecoveryEdge>();
        for (int i = 0; i < _quads.Length; i++)
        for (int edge = 0; edge < 4; edge++)
        {
            int a = _quads[i].Corner(edge), b = _quads[i].Corner(edge + 1);
            AddEdge(edges, a, b, i, edge);
        }
        foreach (var (edge, pair) in edges)
        {
            if (pair.Second < 0 || pair.Invalid ||
                !_triangleEdges.TryGetValue(edge, out MapRecoveryEdge source) ||
                source.Second < 0 || source.Invalid) continue;
            _neighbors[pair.First * 4 + pair.FirstEdge] = pair.Second;
            _neighbors[pair.Second * 4 + pair.SecondEdge] = pair.First;
            _neighborEdges[pair.First * 4 + pair.FirstEdge] = pair.SecondEdge;
            _neighborEdges[pair.Second * 4 + pair.SecondEdge] = pair.FirstEdge;
        }
    }

    private (List<(int Quad, int Rotation)[]> Rows, int Width, int Height) FindGrid(int seed)
    {
        var bestRows = new List<(int Quad, int Rotation)[]> { new[] { (Quad: seed, Rotation: 0) } };
        int bestWidth = 1, bestHeight = 1;
        for (int rotation = 0; rotation < 4; rotation++)
        {
            var (rows, width, height) = GrowGrid((seed, rotation));
            if (width * height <= bestWidth * bestHeight) continue;
            bestRows = rows;
            bestWidth = width;
            bestHeight = height;
        }
        return (bestRows, bestWidth, bestHeight);
    }

    private (List<(int Quad, int Rotation)[]> Rows, int Width, int Height) GrowGrid(
        (int Quad, int Rotation) origin)
    {
        var rows = new List<(int Quad, int Rotation)[]>();
        var visited = new HashSet<int> { origin.Quad };
        var top = new List<(int Quad, int Rotation)> { origin };
        while (top.Count < MaxCellsPerAxis && TryStep(top[^1], 1, out var right) && visited.Add(right.Quad))
            top.Add(right);
        rows.Add(top.ToArray());
        int bestWidth = top.Count, bestHeight = 1;
        int limit = top.Count;
        while (rows.Count < MaxCellsPerAxis)
        {
            var prior = rows[^1];
            var next = new List<(int Quad, int Rotation)>(limit);
            for (int x = 0; x < limit; x++)
            {
                if (!TryStep(prior[x], 2, out var below) || visited.Contains(below.Quad) ||
                    (x > 0 && (!TryStep(next[^1], 1, out var adjacent) || adjacent != below))) break;
                visited.Add(below.Quad);
                next.Add(below);
            }
            if (next.Count == 0) break;
            rows.Add(next.ToArray());
            limit = next.Count;
            if (limit * rows.Count > bestWidth * bestHeight)
            {
                bestWidth = limit;
                bestHeight = rows.Count;
            }
        }
        return (rows, bestWidth, bestHeight);
    }

    private bool TryStep((int Quad, int Rotation) cell, int edge, out (int Quad, int Rotation) next)
    {
        int offset = cell.Quad * 4 + (cell.Rotation + edge) % 4;
        int neighbor = _neighbors[offset];
        next = default;
        if (neighbor < 0 || _emitted[neighbor] ||
            collision[_quads[cell.Quad].First] != collision[_quads[neighbor].First] ||
            !SmoothJoin(_quads[cell.Quad], _quads[neighbor])) return false;
        int opposite = _neighborEdges[offset];
        int rotation = edge switch
        {
            0 => (opposite + 2) % 4,
            1 => (opposite + 1) % 4,
            2 => opposite,
            _ => (opposite + 3) % 4
        };
        next = (neighbor, rotation);
        return true;
    }

    private bool SmoothJoin(MapTerrainQuad first, MapTerrainQuad second)
    {
        Vector3 a = Normal(first), b = Normal(second);
        return Vector3.Dot(a, b) > 0.5f * a.Length() * b.Length();
    }

    private Vector3 Normal(MapTerrainQuad quad)
    {
        Vector3 a = vertices[quad.A].Position, b = vertices[quad.B].Position;
        Vector3 c = vertices[quad.C].Position, d = vertices[quad.D].Position;
        return Vector3.Cross(b - a, c - a) + Vector3.Cross(c - a, d - a);
    }

    private MapTerrain CreateTerrain(int[] grid, int[] flags, int width, int height,
        string material, bool collides, bool hard)
    {
        var terrain = new MapTerrain
        {
            Width = width, Height = height, Material = material,
            Smoothing = hard ? "smoothing_hard" : null,
            Vertices = new Vector3[grid.Length], TextureCoordinates = new Vector2[grid.Length],
            LightmapCoordinates = new Vector2[grid.Length], Colors = new Vector4[grid.Length],
            EdgeFlags = flags
        };
        for (int i = 0; i < grid.Length; i++)
        {
            MapSurfaceVertex vertex = vertices[grid[i]];
            terrain.Vertices[i] = vertex.Position;
            terrain.TextureCoordinates[i] = vertex.Texture;
            terrain.LightmapCoordinates[i] = vertex.Lightmap;
            terrain.Colors[i] = vertex.Color;
        }
        byte page = vertices[grid[0]].LightmapPage;
        if (page < lightmaps.Count && lightmaps[page].Secondary is { } secondary)
            RecoverLightmapSize(terrain, new Vector2(secondary.Width, secondary.Height / 2));
        if (!collides) TerrainContents.SetNonColliding(terrain, true);
        return terrain;
    }

    private static void RecoverLightmapSize(MapTerrain terrain, Vector2 atlas)
    {
        // The runtime atlas can pack multiple tiles into each of two stacked
        // secondary planes. Offsets cancel in the gradients, but scale does not.
        // The weld key keeps every grid on one page.
        const float relativeTolerance = 0.02f;
        float scale = 0;
        int samples = 0;
        foreach (var (a, b, c) in terrain.GetTriangles())
        {
            Vector3 edgeU = terrain.Vertices[b] - terrain.Vertices[a];
            Vector3 edgeV = terrain.Vertices[c] - terrain.Vertices[a];
            Vector3 normal = Vector3.Cross(edgeU, edgeV);
            float areaSquared = normal.LengthSquared();
            if (areaSquared <= 1e-8f) continue;

            Vector2 texelU = (terrain.LightmapCoordinates[b] - terrain.LightmapCoordinates[a]) * atlas;
            Vector2 texelV = (terrain.LightmapCoordinates[c] - terrain.LightmapCoordinates[a]) * atlas;
            Vector3 basisU = Vector3.Cross(edgeV, normal) / areaSquared;
            Vector3 basisV = Vector3.Cross(normal, edgeU) / areaSquared;
            Vector3 reciprocalU = basisU * texelU.X + basisV * texelV.X;
            Vector3 reciprocalV = basisU * texelU.Y + basisV * texelV.Y;
            float u = reciprocalU.Length(), v = reciprocalV.Length();
            if (!float.IsFinite(u) || !float.IsFinite(v) || u <= 0 || v <= 0 ||
                MathF.Abs(u - v) > relativeTolerance * MathF.Max(u, v) ||
                MathF.Abs(Vector3.Dot(reciprocalU, reciprocalV)) > relativeTolerance * u * v) return;
            float candidate = 2 / (u + v);
            if (!float.IsFinite(candidate) || candidate <= 0 ||
                samples > 0 && MathF.Abs(candidate - scale) > relativeTolerance * MathF.Max(candidate, scale))
                return;
            scale = samples == 0 ? candidate : scale + (candidate - scale) / (samples + 1);
            samples++;
        }
        if (samples < 2) return;
        // Suppress atlas rounding noise on whole-unit settings.
        float nearest = MathF.Round(scale);
        terrain.LightmapSize = MathF.Abs(scale - nearest) <= 0.001f * scale ? nearest : scale;
    }

    private int Corner(int triangle, int index) => indices[3 * triangle + index % 3];

    private static (int A, int B) EdgeKey(int a, int b) => a < b ? (a, b) : (b, a);

    private static void AddEdge(Dictionary<(int A, int B), MapRecoveryEdge> edges,
        int a, int b, int item, int localEdge)
    {
        var key = EdgeKey(a, b);
        bool forward = a < b;
        if (!edges.TryGetValue(key, out MapRecoveryEdge pair))
        {
            edges.Add(key, new MapRecoveryEdge(item, localEdge, -1, -1, forward, false));
            return;
        }
        edges[key] = pair.Second < 0 && !pair.Invalid && pair.Forward != forward && pair.First != item
            ? pair with { Second = item, SecondEdge = localEdge }
            : pair with { Invalid = true };
    }

    private bool IsHard(int triangle)
    {
        int a = Corner(triangle, 0), b = Corner(triangle, 1), c = Corner(triangle, 2);
        Vector3 normal = Vector3.Cross(vertices[b].Position - vertices[a].Position,
            vertices[c].Position - vertices[a].Position);
        if (normal.LengthSquared() <= 1e-12f) return false;
        normal = Vector3.Normalize(normal);
        return vertices[a].Follows(normal) && vertices[b].Follows(normal) && vertices[c].Follows(normal);
    }

    private static void Put(int[] grid, int height, int x, int y, int vertex)
    {
        int index = x * height + y;
        if (grid[index] >= 0 && grid[index] != vertex)
            throw new InvalidOperationException("A recovered terrain grid has inconsistent corners.");
        grid[index] = vertex;
    }
}
