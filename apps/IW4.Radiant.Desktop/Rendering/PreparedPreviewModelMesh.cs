using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed record PreparedPreviewModelMesh(SceneVertex[] Vertices,
    IReadOnlyList<(string Material, int Start, int Count)> Batches)
{
    internal static PreparedPreviewModelMesh Build(XModelSource model)
    {
        var materials = new Dictionary<string, List<SceneVertex>>(StringComparer.Ordinal);
        foreach (var (material, a, b, c) in XModelGeometry.GetLocalTriangles(model))
        {
            if (!materials.TryGetValue(material, out List<SceneVertex>? vertices))
                materials.Add(material, vertices = []);
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
        }
        var combined = new List<SceneVertex>();
        var batches = new List<(string Material, int Start, int Count)>();
        foreach (var (material, vertices) in materials)
        {
            batches.Add((material, combined.Count, vertices.Count));
            combined.AddRange(vertices);
        }
        return new PreparedPreviewModelMesh(combined.ToArray(), batches);
    }
}
