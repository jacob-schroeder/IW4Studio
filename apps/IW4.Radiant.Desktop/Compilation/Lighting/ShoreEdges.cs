using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

// Collinear terrain T-junctions have no exact reverse edge in the other mesh.
internal static class ShoreEdges
{
    private const float Tolerance = .01f; // MAP rounding, below the thinnest paint offset
    private static IEnumerable<(ShoreEdge Long, ShoreEdge Short, float From, float To)> Pairs(
        Dictionary<(string, byte, Vector3, Vector3), LightmapChartSide> open, MapBuildSettings settings)
    {
        var sides = new List<ShoreEdge>();
        foreach (var ((material, light, a, b), side) in open)
            if (light == MapBuildSettings.WorldSunIndex && settings.ShoreSmoothingMaterials.Contains(material) &&
                settings.IsShoreEdge(a, b) && side.Normal.Z > .25f)
                sides.Add(new(material, a, b, side));
        sides.Sort((a, b) => b.Length.CompareTo(a.Length));
        for (int i = 0; i < sides.Count; i++)
        for (int j = i + 1; j < sides.Count; j++)
        {
            var u = sides[i];
            var v = sides[j];
            if (u.Material != v.Material || Vector3.Dot(u.Chart.Normal, v.Chart.Normal) < .5f) continue;
            float start = u.At(v.A), end = u.At(v.B);
            // Require opposite winding and both endpoints on the finite segment.
            if (start > end && Vector3.Distance(Vector3.Lerp(u.A, u.B, start), v.A) < Tolerance &&
                Vector3.Distance(Vector3.Lerp(u.A, u.B, end), v.B) < Tolerance)
                yield return (u, v, start, end);
        }
    }

    internal static void Stitch(Dictionary<(string, byte, Vector3, Vector3), LightmapChartSide> open,
        List<(LightmapChartSide A, LightmapChartSide B)> edges, MapBuildSettings settings)
    {
        foreach (var (u, v, from, to) in Pairs(open, settings))
        {
            LightmapChartSide a = u.Chart;
            edges.Add((a with { Start = Vector2.Lerp(a.Start, a.End, from),
                End = Vector2.Lerp(a.Start, a.End, to) }, v.Chart));
        }
    }

    // A short edge also needs the large triangle's interpolated normal at
    // its intermediate vertices. Update every copy, including the inner fan.
    internal static void Smooth(List<MapRenderSurface> surfaces, MapBuildSettings settings)
    {
        if (!settings.StitchLightmaps) return;
        var open = new Dictionary<(string, byte, Vector3, Vector3), LightmapChartSide>();
        var normals = new Dictionary<(string, Vector3), Vector3>();
        var patches = surfaces.Where(s => s.LightmapSize.HasValue && s.SunPrimaryLightIndex == MapBuildSettings.WorldSunIndex &&
            settings.ShoreSmoothingMaterials.Contains(s.Material) && s.Vertices.Length == 3).ToArray();
        foreach (var s in patches)
        for (int i = 0; i < 3; i++)
        {
            var a = s.Vertices[i];
            var b = s.Vertices[(i + 1) % 3];
            if (!settings.IsShoreEdge(a, b)) continue;
            normals[(s.Material, a)] = s.Normals[i];
            normals[(s.Material, b)] = s.Normals[(i + 1) % 3];
            if (!open.Remove((s.Material, MapBuildSettings.WorldSunIndex, b, a)))
                open.TryAdd((s.Material, MapBuildSettings.WorldSunIndex, a, b),
                    new LightmapChartSide(s.Normal, default, default, 0));
        }

        var adjusted = new Dictionary<(string, Vector3), Vector3>();
        foreach (var (u, v, from, to) in Pairs(open, settings))
        {
            var left = normals[(u.Material, u.A)];
            var right = normals[(u.Material, u.B)];
            if (u.A != v.A && u.B != v.A) adjusted[(u.Material, v.A)] = Vector3.Normalize(Vector3.Lerp(left, right, from));
            if (u.A != v.B && u.B != v.B) adjusted[(u.Material, v.B)] = Vector3.Normalize(Vector3.Lerp(left, right, to));
        }
        foreach (var s in patches)
        for (int i = 0; i < 3; i++)
        {
            if (!adjusted.TryGetValue((s.Material, s.Vertices[i]), out var normal)) continue;
            var tangent = s.Tangents[i];
            var oldBitangent = s.Binormals[i];
            float sign = Vector3.Dot(Vector3.Cross(s.Normals[i], tangent), oldBitangent) < 0 ? -1 : 1;
            tangent -= normal * Vector3.Dot(tangent, normal);
            if (tangent.LengthSquared() < 1e-8f)
                tangent = sign * Vector3.Cross(oldBitangent, normal);
            if (!(tangent.LengthSquared() > 1e-8f))
                throw new InvalidDataException("Degenerate beach tangent.");
            s.Normals[i] = normal;
            s.Tangents[i] = Vector3.Normalize(tangent);
            s.Binormals[i] = sign * Vector3.Cross(normal, s.Tangents[i]);
        }
    }
}
