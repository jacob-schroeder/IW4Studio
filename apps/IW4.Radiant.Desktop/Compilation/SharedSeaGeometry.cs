using IW4.Radiant.Desktop.MapSource;
using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation;

// Keep the authored water volumes for collision and scripts while sharing
// render vertices and depth samples across their contiguous upper faces.
internal sealed class SharedSeaGeometry
{
    internal IEnumerable<MapPolygon> Tiles { get; }
    readonly Dictionary<Vector3, byte> opacity = [];
    internal float Alpha(Vector3 p) => opacity[p] / 255f;
    internal SharedSeaGeometry(MapEntity world, MapBuildSettings settings)
    {
        // Discard only redundant render seams. Every join must be full-edge and
        // projection-compatible, including where the offshore brushes get thinner.
        var regions = new Stack<(float X, float Y, float Right, float Top)>();
        MapFace? face = null;
        float surfaceHeight = 0;
        foreach (var brush in world.Brushes)
        foreach (var p in brush.GetPolygons().Where(settings.IsSharedSeaSurface))
        {
            if (face is null)
            {
                face = p.Face;
                surfaceHeight = p.Vertices[0].Z;
            }
            var lo = p.Vertices.Aggregate(Vector3.Min);
            var hi = p.Vertices.Aggregate(Vector3.Max);
            if (p.Vertices.Length != 4 || p.Vertices.Any(v => v.X != lo.X && v.X != hi.X || v.Y != lo.Y && v.Y != hi.Y)
                || p.Vertices.Any(v => v.Z != surfaceHeight) || !OceanSurfaceGeometry.IsTop(p)
                || p.Face.Material != face.Material || p.Face.Projection != face.Projection || BrushLighting.Read(brush))
                throw new InvalidDataException("Shared sea faces require unlit coplanar rectangular tops with one material and projection.");
            var r = (X: lo.X, Y: lo.Y, Right: hi.X, Top: hi.Y);
            while (regions.TryPeek(out var b) &&
                (r.X == b.X && r.Right == b.Right && (r.Top == b.Y || b.Top == r.Y)
                 || r.Y == b.Y && r.Top == b.Top && (r.Right == b.X || b.Right == r.X)))
            {
                regions.Pop();
                r = (Math.Min(r.X, b.X), Math.Min(r.Y, b.Y), Math.Max(r.Right, b.Right), Math.Max(r.Top, b.Top));
            }
            regions.Push(r);
        }
        if (face is null) throw new InvalidDataException("The selected shared sea has no faces.");

        // Both axes include all surviving region edges. Every shared point is
        // sampled just once, even if an adjacent volume contains no dry land.
        float[] xs = Grid(regions.SelectMany(r => new[] { r.X, r.Right }), settings.SharedSeaSpacing);
        float[] ys = Grid(regions.SelectMany(r => new[] { r.Y, r.Top }), settings.SharedSeaSpacing);
        var alpha = BedOpacity(world, xs, ys, surfaceHeight, settings.SharedSeaShelfDepth);
        var tiles = new List<MapPolygon>();
        Vector3 Corner(int x, int y)
        {
            Vector3 point = new(xs[x], ys[y], surfaceHeight);
            opacity[point] = alpha[y, x];
            return point;
        }
        void Emit(int x, int y, int endX, int endY) =>
            tiles.Add(new(face, [Corner(x,y), Corner(endX,y), Corner(endX,endY), Corner(x,endY)]));

        // Retain every varying cell. Compact constant horizontal runs, then
        // only merge vertically when the runs match exactly.
        foreach (var r in regions)
        {
            int left = Array.IndexOf(xs, r.X), right = Array.IndexOf(xs, r.Right);
            int bottom = Array.IndexOf(ys, r.Y), top = Array.IndexOf(ys, r.Top);
            var open = new Dictionary<(int Left, int Right), int>();
            for (int y = bottom; y <= top; y++)
            {
                var next = new Dictionary<(int Left, int Right), int>();
                int x = left;
                while (x < right && y < top)
                {
                    int first = x++;
                    byte a = alpha[y, first];
                    bool Match(int column) => alpha[y, column] == a && alpha[y + 1, column] == a;
                    if (!Match(first) || !Match(x)) { Emit(first, y, x, y + 1); continue; }
                    while (x < right && Match(x + 1)) x++;
                    next[(first,x)] = open.Remove((first,x), out int start) ? start : y;
                }
                foreach (var (run, start) in open) Emit(run.Left, start, run.Right, y);
                open = next;
            }
        }

        // A join can add a center only to a merged constant rectangle. Its
        // inserted edge vertices already have the neighboring tile's samples.
        var joined = OceanSurfaceGeometry.JoinEdges(tiles).ToArray();
        foreach (var tile in joined)
            if (tile.Vertices.Length == 3)
                opacity.TryAdd(tile.Vertices[2], opacity[tile.Vertices[0]]);
        Tiles = joined.OrderBy(t => MathF.Floor(t.Vertices[0].X / settings.SharedSeaTileOrderSpan))
            .ThenBy(t => MathF.Floor(t.Vertices[0].Y / settings.SharedSeaTileOrderSpan));
    }

    static float[] Grid(IEnumerable<float> edges, float spacing)
    {
        float[] bounds = edges.Distinct().Order().ToArray();
        var result = new List<float>();
        for (int i = 1; i < bounds.Length; i++)
        {
            float start = bounds[i-1], length = bounds[i] - start;
            int n = Math.Max(1, (int)MathF.Round(length / spacing));
            for (int j = 0; j < n; j++) result.Add(start + j * length / n);
        }
        result.Add(bounds[^1]);
        return result.ToArray();
    }

    static byte[,] BedOpacity(MapEntity world, float[] xs, float[] ys, float surfaceHeight, float shelfDepth)
    {
        // Rasterize just the solid upper terrain. A piling or a vertical
        // foundation interrupts water by depth testing, never by cutting a
        // transparent window around itself. Open water is fully opaque.
        var result = new byte[ys.Length, xs.Length];
        for (int j = 0; j < ys.Length; j++)
            for (int i = 0; i < xs.Length; i++) result[j,i] = 255;
        static int Begin(float[] axis, float value)
        {
            int index = Array.BinarySearch(axis, value);
            return index < 0 ? ~index : index;
        }
        foreach (var terrain in world.Terrains.Where(t => !TerrainContents.ReadNonColliding(t)))
        {
            var mesh = terrain.GetSurface();
            foreach (var (ia, ib, ic) in mesh.GetTriangles())
            {
                Vector3 a = mesh.Vertices[ia], b = mesh.Vertices[ib], c = mesh.Vertices[ic];
                Vector3 lo = Vector3.Min(a, Vector3.Min(b,c)), hi = Vector3.Max(a, Vector3.Max(b,c));
                Vector3 u = b-a, v = c-a;
                float det = u.X*v.Y-u.Y*v.X;
                if (hi.Z <= surfaceHeight - shelfDepth || det <= 0.001f) continue;
                int first = Begin(xs, lo.X);
                for (int j = Begin(ys, lo.Y); j < ys.Length && ys[j] <= hi.Y; j++)
                for (int i = first; i < xs.Length && xs[i] <= hi.X; i++)
                {
                    float x = xs[i]-a.X, y = ys[j]-a.Y;
                    float s = (x*v.Y-y*v.X)/det, t = (y*u.X-x*u.Y)/det;
                    if (s < -0.0001f || t < -0.0001f || s+t > 1.0001f) continue;
                    float h = Math.Clamp((surfaceHeight - a.Z - s*u.Z - t*v.Z) / shelfDepth, 0, 1);
                    byte opacity = (byte)MathF.Round(255 * h*h*(3-2*h));
                    result[j,i] = Math.Min(result[j,i], opacity);
                }
            }
        }
        // One separable low pass rolls steep cliffs into the shallow band.
        // Leave the deep shelf and fully covered inland points constant.
        var horizontal = (byte[,])result.Clone();
        for (int j = 0; j < ys.Length; j++)
        for (int i = 1; i+1 < xs.Length; i++)
            horizontal[j,i] = (byte)((result[j,i-1] + 2*result[j,i] + result[j,i+1] + 2)/4);
        for (int j = 1; j+1 < ys.Length; j++)
        for (int i = 0; i < xs.Length; i++)
            result[j,i] = (byte)((horizontal[j-1,i] + 2*horizontal[j,i] + horizontal[j+1,i] + 2)/4);
        // At a grazing angle the ray through a shallow vertex can miss the
        // sand shelf and hit the deep floor. Bound its contribution at the
        // contact and fade it quadratically as the water gets deeper.
        for (int j = 0; j < ys.Length; j++)
        for (int i = 0; i < xs.Length; i++)
        {
            int clear = 255 - result[j,i];
            result[j,i] = (byte)(255 - (clear * clear + 139) / 278);
        }
        return result;
    }
}
