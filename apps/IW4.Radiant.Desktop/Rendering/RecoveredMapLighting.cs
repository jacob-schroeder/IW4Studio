using System.Buffers;
using System.Numerics;

namespace IW4.Radiant.Desktop.Rendering;

// The saved v22 BSP is the original bake. Its triangle positions provide the
// correspondence to source meshes without adding lighting fields to iwmap.
internal sealed class RecoveredMapLighting
{
    private readonly Dictionary<(Vector3 A, Vector3 B, Vector3 C),
        (int Lightmap, byte Primary, byte Probe, Vector2 U, Vector2 V, Vector2 W, bool Ambiguous)> _triangles = [];

    internal CompiledBspPreview Preview { get; }

    private RecoveredMapLighting(CompiledBspPreview preview)
    {
        Preview = preview;
        for (int batchIndex = 0; batchIndex < preview.Batches.Length; batchIndex++)
        {
            var batch = preview.Batches[batchIndex];
            int lightmap = preview.BatchLightmapIndices[batchIndex];
            if (lightmap < 0) continue;
            byte primary = preview.BatchPrimaryLightIndices[batchIndex];
            byte probe = preview.BatchReflectionProbeIndices[batchIndex];
            for (int index = batch.Start; index < batch.Start + batch.Count; index += 3)
            {
                Vector3 a = preview.Vertices[index].Position;
                Vector3 b = preview.Vertices[index + 1].Position;
                Vector3 c = preview.Vertices[index + 2].Position;
                if (a == b || b == c || c == a) continue;
                var key = Sort(a, b, c);
                Vector2 u = Uv(key.A);
                Vector2 v = Uv(key.B);
                Vector2 w = Uv(key.C);
                var value = (lightmap, primary, probe, u, v, w, Ambiguous: false);
                if (_triangles.TryGetValue(key, out var prior))
                {
                    if (prior.Lightmap != lightmap || prior.Primary != primary || prior.Probe != probe ||
                        prior.U != u || prior.V != v || prior.W != w)
                        _triangles[key] = (prior.Lightmap, prior.Primary, prior.Probe,
                            prior.U, prior.V, prior.W, Ambiguous: true);
                }
                else _triangles.Add(key, value);

                Vector2 Uv(Vector3 point) =>
                    preview.LightmapUvs[index + (point == a ? 0 : point == b ? 1 : 2)];
            }
        }
    }

    internal static RecoveredMapLighting Read(string bspPath) => new(CompiledBspPreview.ReadRecovered(bspPath));

    // Source batches combine many surfaces of the same material. Keep each
    // page, primary light and probe together, including an unbaked group for
    // newly edited triangles. Reorder the camera copy only.
    internal IEnumerable<(int Start, int Count, int Lightmap, byte Primary, byte Probe)> GroupTriangles(
        SceneVertex[] vertices, Vector2[] lightmapUvs, int start, int count)
    {
        var groups = new Dictionary<(int Lightmap, byte Primary, byte Probe),
            List<(int Index, Vector2 A, Vector2 B, Vector2 C)>>();
        for (int i = start; i < start + count; i += 3)
        {
            if (!TryMatch(vertices[i].Position, vertices[i + 1].Position, vertices[i + 2].Position, out var match))
                match.Lightmap = CompiledBspPreview.NoLightmap;
            var key = (match.Lightmap, match.Primary, match.Probe);
            if (!groups.TryGetValue(key, out var triangles)) groups.Add(key, triangles = []);
            triangles.Add((i, match.A, match.B, match.C));
        }
        SceneVertex[] copy = ArrayPool<SceneVertex>.Shared.Rent(count);
        try
        {
            Array.Copy(vertices, start, copy, 0, count);
            int next = start;
            foreach (var (key, triangles) in groups)
            {
                int first = next;
                foreach (var triangle in triangles)
                {
                    Array.Copy(copy, triangle.Index - start, vertices, next, 3);
                    lightmapUvs[next++] = triangle.A;
                    lightmapUvs[next++] = triangle.B;
                    lightmapUvs[next++] = triangle.C;
                }
                yield return (first, next - first, key.Lightmap, key.Primary, key.Probe);
            }
        }
        finally { ArrayPool<SceneVertex>.Shared.Return(copy); }
    }

    private bool TryMatch(Vector3 a, Vector3 b, Vector3 c,
        out (int Lightmap, byte Primary, byte Probe, Vector2 A, Vector2 B, Vector2 C) match)
    {
        match = default;
        if (a == b || b == c || c == a)
            return false;
        var key = Sort(a, b, c);
        if (!_triangles.TryGetValue(key, out var source) || source.Ambiguous)
            return false;
        Vector2 Uv(Vector3 point) => point == key.A ? source.U : point == key.B ? source.V : source.W;
        match = (source.Lightmap, source.Primary, source.Probe, Uv(a), Uv(b), Uv(c));
        return true;
    }

    private static (Vector3 A, Vector3 B, Vector3 C) Sort(Vector3 a, Vector3 b, Vector3 c)
    {
        if (Compare(a, b) > 0) (a, b) = (b, a);
        if (Compare(b, c) > 0) (b, c) = (c, b);
        if (Compare(a, b) > 0) (a, b) = (b, a);
        return (a, b, c);
    }

    private static int Compare(Vector3 a, Vector3 b)
    {
        int order = a.X.CompareTo(b.X);
        if (order != 0) return order;
        order = a.Y.CompareTo(b.Y);
        return order != 0 ? order : a.Z.CompareTo(b.Z);
    }
}
