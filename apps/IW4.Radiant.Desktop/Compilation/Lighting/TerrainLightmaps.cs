using System.Numerics;
using IW4.Game.Codecs.GfxMap;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

// A terrain triangle owns a separate rotated chart. Its border samples are
// clamped to that triangle, so the two filters at a shared edge can disagree.
internal static class TerrainLightmaps
{
    // One tent pass inside each padded chart. Filter visibility before
    // stitching edges. No tap may cross a page's light lookup row or sample
    // another chart, even where two unrelated faces share an atlas.
    internal static void FilterVisibility(byte[] pixels, int left, int top, int width, int height)
    {
        const int stride = GfxLightmapCodec.PrimaryWidth;
        Span<int> rows = stackalloc int[3 * width];
        for (int y = 0; y < height; y++)
        {
            int offset = (top + y) * stride + left;
            int row = (y % 3) * width;
            for (int x = 0; x < width; x++)
            {
                int at = offset + x;
                rows[row + x] = pixels[x == 0 ? at : at - 1] + 2 * pixels[at] +
                    pixels[x == width - 1 ? at : at + 1];
            }
            if (y == 0) continue;
            int prev = ((y + 2) % 3) * width;
            int first = y == 1 ? prev : ((y + 1) % 3) * width;
            for (int x = 0; x < width; x++)
            {
                pixels[offset - stride + x] = (byte)((rows[first + x] + 2 * rows[prev + x] + rows[row + x] + 8) >> 4);
                if (y == height - 1)
                    pixels[offset + x] = (byte)((rows[prev + x] + 3 * rows[row + x] + 8) >> 4);
            }
        }
    }

    internal static void Stitch(IReadOnlyList<(byte[] Primary, byte[] Secondary)> pages,
        IEnumerable<LightmapChartFace> terrain, MapBuildSettings settings, CancellationToken cancellation)
    {
        var open = new Dictionary<(string, byte, Vector3, Vector3), LightmapChartSide>();
        var edges = new List<(LightmapChartSide A, LightmapChartSide B)>();
        foreach (var face in terrain)
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            Vector3 a = face.Points[i], b = face.Points[j];
            // Only pair opposite windings of the same paint pass and light.
            // A discontinuity at a hard cliff, another layer or a wall is intentional.
            if (!open.Remove((face.Material, face.Light, b, a), out LightmapChartSide other))
                open.TryAdd((face.Material, face.Light, a, b),
                    new LightmapChartSide(face.Normal, face.UV[i], face.UV[j], face.Page));
            else if (Vector3.Dot(other.Normal, face.Normal) > 0.82f ||
                (settings.ShoreSlopeMaterials.Contains(face.Material) && face.Light == MapBuildSettings.WorldSunIndex &&
                    settings.IsShoreEdge(a, b) &&
                    face.Normal.Z > .25f && other.Normal.Z > .25f && Vector3.Dot(other.Normal, face.Normal) > .5f))
                edges.Add((other, new LightmapChartSide(face.Normal, face.UV[j], face.UV[i], face.Page)));
        }

        ShoreEdges.Stitch(open, edges, settings);

        // A continuous slope can change ground material or become a painted
        // layer. Join only opposite-facing edges with compatible sun masks.
        // Preserve hard ridges, vertical faces and local-light boundaries.
        var ground = new Dictionary<(Vector3, Vector3), LightmapChartSide>();
        foreach (var ((material, light, a, b), side) in open)
        {
            if (light != MapBuildSettings.WorldSunIndex || side.Normal.Z <= 0 ||
                !settings.TerrainCrossMaterialStitchMaterials.Contains(material))
                continue;
            ground.TryAdd((a, b), side);
            if (ground.TryGetValue((b, a), out var other) &&
                Vector3.Dot(side.Normal, other.Normal) > (settings.IsShoreEdge(a, b) ? .85f : .92f))
                edges.Add((other, side with { Start = side.End, End = side.Start }));
        }

        // Only the exposed border of a paint layer needs a second partner.
        // Remove its authored lift for the lookup, allowing for MAP rounding.
        static Vector3 Key(Vector3 p) => new(p.X, p.Y, MathF.Round(p.Z * 256));
        var border = new Dictionary<(Vector3, Vector3), LightmapChartSide>();
        foreach (var ((a, b), side) in ground)
            border.TryAdd((Key(a), Key(b)), side);
        foreach (var ((material, light, a, b), side) in open)
        {
            if (light != MapBuildSettings.WorldSunIndex || side.Normal.Z <= 0 ||
                !settings.TerrainPaintLiftByMaterial.TryGetValue(material, out float lift) || lift == 0) continue;
            var offset = new Vector3(0, 0, lift);
            if (border.TryGetValue((Key(b - offset), Key(a - offset)), out var other) &&
                Vector3.Dot(side.Normal, other.Normal) > .92f)
                edges.Add((other, side with { Start = side.End, End = side.Start }));
        }

        Apply(pages, edges, cancellation);
    }

    internal static void Apply(IReadOnlyList<(byte[] Primary, byte[] Secondary)> pages,
        List<(LightmapChartSide A, LightmapChartSide B)> edges, CancellationToken cancellation)
    {
        // Project the difference back onto the four actual filter taps on
        // each side, revisiting shared corners in both directions. Untouched
        // interiors, the primary lookup row and secondary alpha stay intact.
        for (int pass = 0; pass < 12; pass++)
        {
            cancellation.ThrowIfCancellationRequested();
            bool reverse = (pass & 1) != 0;
            for (int i = 0; i < edges.Count; i++)
            {
                var (a, b) = edges[reverse ? edges.Count - 1 - i : i];
                var left = pages[a.Page];
                var right = pages[b.Page];
                Match(a, b, left.Primary, right.Primary, GfxLightmapCodec.PrimaryWidth, 1, reverse);
                Match(a, b, left.Secondary, right.Secondary, GfxLightmapCodec.SecondaryWidth, 4, reverse);
            }
        }
    }

    static void Match(LightmapChartSide a, LightmapChartSide b, byte[] left, byte[] right, int width, int stride, bool reverse)
    {
        float span = MathF.Max(Vector2.Distance(a.Start, a.End), Vector2.Distance(b.Start, b.End));
        int steps = Math.Max(1, (int)MathF.Ceiling(2 * width * span));
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)(reverse ? steps - i : i) / steps;
            var x = new LightmapEdgeFilter(Vector2.Lerp(a.Start, a.End, t), width, stride);
            var y = new LightmapEdgeFilter(Vector2.Lerp(b.Start, b.End, t), width, stride);
            for (int channel = 0; channel < (stride == 1 ? 1 : 3); channel++)
            {
                float u = x.Read(left, channel);
                float v = y.Read(right, channel);
                if (MathF.Abs(u - v) < 1f) continue;
                // The shadow mask stores visibility directly. The upper RGB
                // plane is sqrt-encoded irradiance. Average both in linear light.
                float target = stride == 1 ? (u + v) * .5f : MathF.Sqrt((u*u + v*v) * .5f);
                x.Adjust(left, channel, target - u);
                y.Adjust(right, channel, target - v);
            }
        }
    }

}
