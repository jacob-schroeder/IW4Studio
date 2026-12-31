using System.Numerics;
using IW4.Game.Codecs.GfxMap;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

// A long brush slab can meet two or more short ones.
// Work in world coordinates first. The adjoining charts can be rotated,
// differently sized or on different pages.
internal static class BrushLightmaps
{
    const int Width = GfxLightmapCodec.SecondaryWidth;
    const int SpikeThreshold = 40;
    internal static void Stitch(IReadOnlyList<(byte[] Primary, byte[] Secondary)> pages,
        IEnumerable<LightmapChartFace> brushes, CancellationToken cancellation)
    {
        var lines = new Dictionary<(string, byte, Vector3, int, Vector3), List<BrushEdgeSegment>>();
        var edges = new List<(LightmapChartSide A, LightmapChartSide B)>();
        foreach (var face in brushes)
        {
            cancellation.ThrowIfCancellationRequested();
            var p = face.Points;
            // Only rectangular charts have a fully occupied bounding box.
            if (p.Length == 4 && Axis(p[1] - p[0]) >= 0 && Axis(p[2] - p[1]) >= 0 &&
                p[3] - p[0] == p[2] - p[1])
            {
                Vector2 lo = Vector2.Min(face.UV[0], face.UV[2]) * Width - new Vector2(.5f);
                Vector2 hi = Vector2.Max(face.UV[0], face.UV[2]) * Width - new Vector2(.5f);
                FixSpikes(pages[face.Page].Secondary, lo, hi);
            }
            for (int i = 0; i < p.Length; i++)
            {
                int j = (i + 1) % p.Length;
                Vector3 a = p[i], b = p[j];
                int axis = Axis(b - a);
                if (axis < 0) continue;
                Vector3 origin = a;
                origin[axis] = 0;
                var key = (face.Material, face.Light, face.Normal, axis, origin);
                if (!lines.TryGetValue(key, out var line)) lines[key] = line = [];
                var segment = new BrushEdgeSegment(a[axis], b[axis],
                    new LightmapChartSide(face.Normal, face.UV[i], face.UV[j], face.Page));
                foreach (var other in line)
                {
                    // Only opposite windings on the same line and plane can
                    // form an interior joint. A point contact is not an edge.
                    if ((segment.From < segment.To) == (other.From < other.To)) continue;
                    float start = MathF.Max(MathF.Min(segment.From, segment.To), MathF.Min(other.From, other.To));
                    float end = MathF.Min(MathF.Max(segment.From, segment.To), MathF.Max(other.From, other.To));
                    if (end <= start) continue;
                    var overlap = segment.Slice(start, end);
                    // A usable overlap must cover at least one sample of the
                    // primary shadow mask, even on a very thin wall segment.
                    if (Vector2.Distance(overlap.Start, overlap.End) * GfxLightmapCodec.PrimaryWidth >= 1)
                        edges.Add((overlap, other.Slice(start, end)));
                }
                line.Add(segment);
            }
        }
        TerrainLightmaps.Apply(pages, edges, cancellation);
    }

    static int Axis(Vector3 v) =>
        v.X != 0 && v.Y == 0 && v.Z == 0 ? 0 :
        v.X == 0 && v.Y != 0 && v.Z == 0 ? 1 :
        v.X == 0 && v.Y == 0 && v.Z != 0 ? 2 : -1;

    // Only isolated extrema qualify. Two texels of margin keep the
    // neighbors' own 3x3 tests inside this face. Queue edits so corrected
    // samples can never trigger further corrections.
    static void FixSpikes(byte[] rgb, Vector2 lo, Vector2 hi)
    {
        List<(int Offset, Vector3 Color)>? edits = null;
        int Brightness(int i) => (rgb[i] + 2 * rgb[i + 1] + rgb[i + 2]) / 4;
        Vector3 Color(int i) => new(rgb[i], rgb[i + 1], rgb[i + 2]);
        bool IsExtreme(int at, out int low, out int high)
        {
            int center = Brightness(at);
            low = high = at - 4;
            if (Math.Abs(center - Brightness(low)) < SpikeThreshold) return false;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (x == 0 && y == 0) continue;
                int i = at + (y * Width + x) * 4;
                int value = Brightness(i);
                if (value < Brightness(low)) low = i;
                if (value > Brightness(high)) high = i;
            }
            return Math.Max(Brightness(low) - center, center - Brightness(high)) >= SpikeThreshold;
        }

        for (int y = (int)MathF.Ceiling(lo.Y) + 2; y <= hi.Y - 2; y++)
        for (int x = (int)MathF.Ceiling(lo.X) + 2; x <= hi.X - 2; x++)
        {
            int at = (y * Width + x) * 4;
            if (!IsExtreme(at, out int low, out int high)) continue;
            Vector3 sum = Vector3.Zero;
            bool paired = false;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int tap = at + (dy * Width + dx) * 4;
                paired |= IsExtreme(tap, out _, out _);
                Vector3 color = Color(tap);
                sum += color * color;
            }
            if (paired) continue;
            // For a uniform neighborhood, average square-root encoded RGB in linear light.
            // At a shadow edge clamp to the nearest observed light level so
            // a correction cannot drag sunlight into the shaded side.
            int center = Brightness(at);
            int gap = Math.Max(Brightness(low) - center, center - Brightness(high));
            Vector3 target = gap >= 1.5f * (Brightness(high) - Brightness(low))
                ? Vector3.SquareRoot(sum / 8)
                : Color(center < Brightness(low) ? low : high);
            (edits ??= []).Add((at, target));
        }
        if (edits is null) return;
        foreach (var (at, color) in edits)
            for (int c = 0; c < 3; c++) rgb[at + c] = (byte)MathF.Round(color[c]);
    }
}
