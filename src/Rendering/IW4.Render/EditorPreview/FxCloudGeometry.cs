using System.Numerics;

namespace IW4.Render.EditorPreview;

internal static class FxCloudGeometry
{
    internal const int ParticleCount = 8 * 8 * 16;
    internal static readonly Vector3[] Centers = CreateCenters();

    // default_mp.elf 0x344CD0 uses UVs and indices from 0x51604C..0x5160DB.
    private static readonly Vector2[] Quad = [Vector2.Zero, Vector2.UnitY, Vector2.UnitX, Vector2.One];
    private static readonly Vector2[] Strip =
    [
        Vector2.Zero, Vector2.UnitX, new(0, .3333f), new(1, .3333f),
        new(0, .6667f), new(1, .6667f), Vector2.UnitY, Vector2.One
    ];

    internal static ReadOnlySpan<Vector2> Corners(bool spark) => spark ? Strip : Quad;

    internal static ReadOnlySpan<ushort> Indices(bool spark) => spark
        ? [0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5, 4, 6, 5, 5, 6, 7]
        : [0, 1, 2, 2, 1, 3];

    internal static Vector4 ViewAxis(in FxCloudFrame frame, Vector3 right, Vector3 up)
    {
        // 0x397818 projects the normalized trail direction, retaining the
        // signed threshold and minimum length of the second axis.
        Vector2 radius = frame.Radius;
        var diagonal = new Vector4(radius.X, 0, 0, radius.Y);
        if (radius.X == radius.Y || frame.Velocity.LengthSquared() == 0) return diagonal;
        Vector3 direction = -Vector3.Normalize(frame.Velocity) * radius.Y;
        var axis = new Vector2(Vector3.Dot(direction, right), Vector3.Dot(direction, up));
        if (axis.X < .001f && axis.Y < .001f) return diagonal;
        float scale = radius.X / axis.Length();
        Vector2 horizontal = new Vector2(axis.Y, -axis.X) * scale;
        axis *= Math.Max(1, scale);
        return new Vector4(horizontal, axis.X, axis.Y);
    }

    // Radiant draws source materials as triangles. Sample the same sorted
    // cloud across its full radius within the authoring viewport's budget.
    internal static void AppendTriangles(in FxCloudInstance cloud, Vector3 eye, int budget,
        List<FxPreviewVertex> vertices)
    {
        ReadOnlySpan<ushort> indices = Indices(cloud.Spark);
        ReadOnlySpan<Vector2> corners = Corners(cloud.Spark);
        int available = ParticleCount >> (int)cloud.Shape;
        int count = Math.Min(available, budget / indices.Length);
        if (count == 0) return;
        Vector3 normal = eye - Center(cloud.Current, Vector3.Zero);
        normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitY;
        Vector3 right = Vector3.Cross(Vector3.UnitZ, normal);
        right = right.LengthSquared() > 0 ? Vector3.Normalize(right) : Vector3.UnitX;
        Vector3 up = Vector3.Cross(normal, right);
        Vector4 axis = ViewAxis(cloud.Current, right, up);
        Span<FxPreviewVertex> quad = stackalloc FxPreviewVertex[8];
        for (int i = 0; i < count; i++)
        {
            Vector3 point = Centers[(2 * i + 1) * available / (2 * count)];
            Vector3 current = Center(cloud.Current, point);
            Vector3 middle = cloud.Spark ? Center(cloud.Middle, point) : current;
            Vector3 oldest = cloud.Spark ? Center(cloud.Oldest, point) : current;
            for (int j = 0; j < corners.Length; j++)
            {
                Vector2 uv = corners[j];
                Vector2 corner = uv * 2 - Vector2.One;
                Vector3 center = current;
                Vector4 color = cloud.Current.Color;
                Vector4 basis = axis;
                if (cloud.Spark)
                {
                    float t = uv.Y * 2;
                    bool head = t <= 1;
                    var first = head ? cloud.Current : cloud.Middle;
                    var last = head ? cloud.Middle : cloud.Oldest;
                    if (!head) t -= 1;
                    center = Vector3.Lerp(head ? current : middle, head ? middle : oldest, t);
                    color = Vector4.Lerp(first.Color, last.Color, t);
                    float radius = float.Lerp(first.Radius.X, last.Radius.X, t);
                    basis = new Vector4(radius, 0, 0, radius);
                }
                Vector3 position = center + right * (corner.X * basis.X + corner.Y * basis.Z) -
                    up * (corner.X * basis.Y + corner.Y * basis.W);
                quad[j] = new FxPreviewVertex(position, normal, uv, color, right, hasTangent: true);
            }
            foreach (ushort index in indices) vertices.Add(quad[index]);
        }

        static Vector3 Center(in FxCloudFrame frame, Vector3 point) =>
            new Vector3(frame.Placement.X, frame.Placement.Y, frame.Placement.Z) +
            Vector3.Transform(point, frame.Rotation) * frame.Placement.W;
    }

    // default_mp.elf 0x344CD0 builds both buffers from the same jittered
    // lattice. 0x344908 sorts whole particles by increasing squared radius.
    private static Vector3[] CreateCenters()
    {
        // 0x4AA298 shuffles the generator through a 32-word table. The editor
        // starts a fresh stream because the game's prior RNG use is unknown.
        uint state = 0;
        uint Advance() => state = unchecked(state * 1664525 + 1013904223);
        for (int i = 0; i < 8; i++) Advance();
        var table = new uint[32];
        for (int i = 0; i < table.Length; i++) table[i] = Advance();
        uint previous = table[^1];
        float Jitter()
        {
            ref uint slot = ref table[previous & 31];
            previous = slot;
            slot = Advance();
            return (previous & 0x3fffffff) * (1f / 1073741824f);
        }

        var centers = new Vector3[ParticleCount];
        int index = 0;
        for (int x = 0; x < 8; x++)
        for (int y = 0; y < 8; y++)
        for (int z = 0; z < 16; z++)
            centers[index++] = new Vector3(
                (x + Jitter()) * .25f - 1, (y + Jitter()) * .25f - 1, (z + Jitter()) * .125f - 1);
        Array.Sort(centers, (a, b) => a.LengthSquared().CompareTo(b.LengthSquared()));
        return centers;
    }
}
