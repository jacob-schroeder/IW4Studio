using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource;

internal sealed class MapTerrain
{
    private PickingCache? _pickingCache;

    private sealed class PickingCache(int width, int height, Vector3[] controls, MapTerrain surface)
    {
        internal readonly int Width = width, Height = height;
        internal readonly Vector3[] Controls = controls;
        internal readonly MapTerrain Surface = surface;
    }

    // Native iwmap curves share the mesh attributes, but the vertices are quadratic control points.
    public bool IsCurve { get; set; }
    public string Material { get; set; } = "";
    public string Lightmap { get; set; } = "lightmap_gray";
    public List<string> Directives { get; } = [];
    public string? Smoothing { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public float LightmapSize { get; set; } = 16;
    public int Subdivision { get; set; } = 8;
    // Radiant serializes columns first: column * Height + row.
    public Vector3[] Vertices { get; set; } = [];
    public Vector2[] TextureCoordinates { get; set; } = [];
    public Vector2[] LightmapCoordinates { get; set; } = [];
    public Vector4[] Colors { get; set; } = [];
    public int[] EdgeFlags { get; set; } = [];

    public MapTerrain GetSurface() => IsCurve ? PatchGeometry.Evaluate(this) : this;

    // Vertex editing writes directly into the control array during a drag.
    internal MapTerrain GetPickingSurface()
    {
        if (!IsCurve) return this;
        if (_pickingCache is { } cached && cached.Width == Width && cached.Height == Height &&
            cached.Controls.AsSpan().SequenceEqual(Vertices)) return cached.Surface;
        MapTerrain surface = PatchGeometry.EvaluatePositions(this);
        _pickingCache = new PickingCache(Width, Height, (Vector3[])Vertices.Clone(), surface);
        return surface;
    }

    internal (Vector3 Min, Vector3 Max) GetPickingBounds()
    {
        var (min, max) = GetBounds();
        if (!IsCurve) return (min, max);
        // Quadratic patch points lie in the control hull. Leave room for float
        // evaluation roundoff before using it to reject a ray or screen query.
        Vector3 padding = (Vector3.Abs(min) + Vector3.Abs(max) + Vector3.One) * (8f / 8388608f);
        return (min - padding, max + padding);
    }

    public IEnumerable<(int A, int B, int C)> GetTriangles()
    {
        // A native single-triangle mesh repeats its last corner in both
        // columns. The empty half must not become a second collision triangle.
        if (Width == 2 && Height == 2 && Vertices[1] == Vertices[3])
        {
            yield return (0, 2, (EdgeFlags[0] & 1) != 0 ? 1 : 3);
            yield break;
        }
        for (int x = 0; x < Width - 1; x++)
        for (int y = 0; y < Height - 1; y++)
        {
            int a = x * Height + y, b = (x + 1) * Height + y, c = b + 1, d = a + 1;
            if ((EdgeFlags[a] & 1) != 0)
            {
                yield return (a, b, d);
                yield return (b, c, d);
            }
            else
            {
                yield return (a, b, c);
                yield return (a, c, d);
            }
        }
    }

    public (Vector3 Min, Vector3 Max) GetBounds()
    {
        Vector3 min = Vertices.First(), max = min;
        foreach (Vector3 vertex in Vertices.AsSpan(1))
        {
            min = Vector3.Min(min, vertex);
            max = Vector3.Max(max, vertex);
        }
        return (min, max);
    }

    public void Translate(Vector3 offset)
    {
        Transform(Matrix4x4.CreateTranslation(offset));
    }

    public bool Transform(Matrix4x4 transform, IReadOnlyCollection<int>? vertexIndices = null)
    {
        if (!float.IsFinite(transform.M11) || !float.IsFinite(transform.M12) || !float.IsFinite(transform.M13) ||
            !float.IsFinite(transform.M21) || !float.IsFinite(transform.M22) || !float.IsFinite(transform.M23) ||
            !float.IsFinite(transform.M31) || !float.IsFinite(transform.M32) || !float.IsFinite(transform.M33) ||
            !float.IsFinite(transform.M41) || !float.IsFinite(transform.M42) || !float.IsFinite(transform.M43) ||
            transform.M14 != 0 || transform.M24 != 0 || transform.M34 != 0 || transform.M44 != 1)
            throw new ArgumentException("Terrain transforms must be finite affine matrices.", nameof(transform));

        int[] indices = vertexIndices is null
            ? Enumerable.Range(0, Vertices.Length).ToArray()
            : vertexIndices.Distinct().ToArray();
        var positions = new Vector3[indices.Length];
        bool changed = false;
        for (int i = 0; i < indices.Length; i++)
        {
            int index = indices[i];
            if ((uint)index >= (uint)Vertices.Length)
                throw new ArgumentOutOfRangeException(nameof(vertexIndices), "A selected terrain vertex no longer exists.");
            Vector3 position = Vector3.Transform(Vertices[index], transform);
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                throw new InvalidOperationException("The terrain transform would produce a nonfinite vertex.");
            positions[i] = position;
            changed |= position != Vertices[index];
        }
        if (!changed) return false;
        for (int i = 0; i < indices.Length; i++)
            Vertices[indices[i]] = positions[i];
        return true;
    }

    internal MapTerrain CreateOverlay(string material)
    {
        MapTerrain overlay = Clone();
        overlay.Material = material;
        TerrainContents.SetNonColliding(overlay, true);
        return overlay;
    }

    public MapTerrain Clone()
    {
        var copy = new MapTerrain
        {
            IsCurve = IsCurve,
            Material = Material, Lightmap = Lightmap, Smoothing = Smoothing,
            Width = Width, Height = Height, LightmapSize = LightmapSize, Subdivision = Subdivision,
            Vertices = (Vector3[])Vertices.Clone(), TextureCoordinates = (Vector2[])TextureCoordinates.Clone(),
            LightmapCoordinates = (Vector2[])LightmapCoordinates.Clone(), Colors = (Vector4[])Colors.Clone(),
            EdgeFlags = (int[])EdgeFlags.Clone()
        };
        copy.Directives.AddRange(Directives);
        return copy;
    }

    public static MapTerrain Create(Vector3 origin, float spacing, int count, string material)
    {
        var terrain = new MapTerrain
        {
            Width = count, Height = count, Material = material,
            Vertices = new Vector3[count * count], TextureCoordinates = new Vector2[count * count],
            LightmapCoordinates = new Vector2[count * count], Colors = new Vector4[count * count],
            EdgeFlags = new int[count * count]
        };
        for (int x = 0; x < count; x++)
        for (int y = 0; y < count; y++)
        {
            int index = x * count + y;
            terrain.Vertices[index] = origin + new Vector3(x * spacing, y * spacing, 0);
            terrain.TextureCoordinates[index] = new Vector2(x * spacing, y * spacing) / 128;
            terrain.LightmapCoordinates[index] = new Vector2(x, y) / (count - 1);
            terrain.Colors[index] = Vector4.One;
        }
        return terrain;
    }
}
