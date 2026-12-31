using System.Buffers;
using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Codecs.GfxMap;
using IW4.Render.WebGpu;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal static class BrushLightmapCompiler
{
    // Brushes do not author a usable bake density; retain the existing four-unit baseline when capacity permits.
    private const float BrushLuxelSize = 4;
    private const int Border = 2;

    // Narrow faces need more rows to fill a ray batch. Keep the existing eight-row
    // minimum for wide faces and bound scratch space to about one sun batch (16 rays/luxel).
    // Diffuse work retains its own ray-capacity splitting and overlaps CPU shading.
    private static int GpuBandHeight(int width, int height)
        => Math.Min(height, Math.Max(8, WebGpuRayTraversal.MaximumRayCount / 16 / width));

    internal static (IReadOnlyList<GfxLightmapArray> Lightmaps, Vector2[][] FaceUvs, byte[] FaceLightmapIndices)
        BakeLightmaps(BrushLightingScene scene, WebGpuRayTraversal? traversal, IProgress<string>? progress = null)
    {
        var lightmaps = new List<GfxLightmapArray>();
        var rawPages = new List<(byte[] Primary, byte[] Secondary)>();
        var faceLayouts = new List<FaceLayout>();
        var faceUvs = new Vector2[scene.Polygons.Count][];
        var faceIndices = new byte[scene.Polygons.Count];
        float[] luxelSizes = ChooseLuxelSizes(scene, faceUvs, out AtlasPlacement?[] placements, out long totalLuxels);
        progress?.Report($"Direct lighting: 0/{totalLuxels} luxels completed.");
        long directLuxels = 0;
        int directBucket = 0;
        byte[] primary = new byte[GfxLightmapCodec.PrimaryWidth * GfxLightmapCodec.PrimaryHeight];
        byte[] secondary = new byte[GfxLightmapCodec.SecondaryWidth * GfxLightmapCodec.SecondaryHeight * 4];
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = scene.CancellationToken,
            // Scale with available processors, leaving headroom on machines with more than two.
            MaxDegreeOfParallelism = Environment.ProcessorCount > 2
                ? Environment.ProcessorCount - 1 : Environment.ProcessorCount
        };
        int cursorX, cursorY;
        for (int faceIndex = 0; faceIndex < scene.Polygons.Count; faceIndex++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            MapRenderSurface polygon = scene.Polygons[faceIndex];
            byte primaryLight = scene.PrimaryLightForFace(faceIndex);
            byte sunIndex = polygon.SunPrimaryLightIndex;
            // Water shaders use native spectra, lights and reflection probes, not lightmaps.
            // Subdivision must not turn every wave cell into an unused CPU lighting bake.
            if (scene.IsSky(faceIndex) || scene.IsWater(faceIndex))
            {
                // Sky and water keep the native sentinel even with a smaller bake budget.
                faceIndices[faceIndex] = D3dbspGfxCodec.NoLightmapIndex;
                continue;
            }
            Vector3 normal = polygon.Normal, anchor = polygon.Vertices[0];
            Vector3 uAxis = Vector3.Normalize(polygon.Vertices[1] - anchor);
            Vector3 vAxis = Vector3.Normalize(Vector3.Cross(normal, uAxis));
            Vector2[] coordinates = faceUvs[faceIndex];
            Vector2 minimum = coordinates.Aggregate(Vector2.Min);
            float luxelSize = luxelSizes[faceIndex];
            AtlasPlacement placement = placements[faceIndex] ??
                throw new InvalidOperationException($"Lightmap layout missing for face {faceIndex}.");
            int width = placement.Width;
            int height = placement.Height;
            if (placement.Page != rawPages.Count)
            {
                Flush();
                primary = new byte[primary.Length];
                secondary = new byte[secondary.Length];
            }
            cursorX = placement.X;
            cursorY = placement.Y + (scene.HasPrimaryLocalLights ? 1 : 0);
            faceIndices[faceIndex] = checked((byte)placement.Page);
            var layout = new FaceLayout(placement.Page, cursorX, cursorY, width, height,
                polygon, anchor, uAxis, vAxis, minimum, luxelSize);
            faceLayouts.Add(layout);
            // The cache starts at the padded tile origin, using this compiler's border width.
            bool recordDirect = scene.BeginDirectFace(faceIndex, anchor, uAxis, vAxis,
                minimum - new Vector2(Border * luxelSize),
                luxelSize, width, height);
            for (int vertex = 0; vertex < coordinates.Length; vertex++)
                coordinates[vertex] = new Vector2(
                    (cursorX + Border + (coordinates[vertex].X - minimum.X) / luxelSize + 0.5f) / GfxLightmapCodec.SecondaryWidth,
                    (cursorY + Border + (coordinates[vertex].Y - minimum.Y) / luxelSize + 0.5f) / GfxLightmapCodec.SecondaryPlaneHeight);

            // Dispatch and readback dominate when a face cannot fill one ray batch.
            if (traversal is null || width * height * BrushLightingScene.DirectRaysPerLuxel < WebGpuRayTraversal.MaximumRayCount)
            {
                Parallel.For(0, height, parallelOptions, y => BakeRow(y));
                directLuxels += (long)width * height;
                ReportProgress(progress, "Direct lighting", "luxels", directLuxels, totalLuxels, ref directBucket);
            }
            else
            {
                int bandHeight = GpuBandHeight(width, height);
                int capacity = width * Math.Min(bandHeight, height) * 4;
                int sunCapacity = capacity * 4;
                var points = ArrayPool<Vector3>.Shared.Rent(capacity);
                var normals = ArrayPool<Vector3>.Shared.Rent(capacity);
                var irradiances = ArrayPool<Vector3>.Shared.Rent(capacity);
                var sunPoints = ArrayPool<Vector3>.Shared.Rent(sunCapacity);
                var sunVisibility = ArrayPool<float>.Shared.Rent(sunCapacity);
                var sunRowOffsets = new int[bandHeight];
                // Cache rows include the final column even when it falls between regular samples.
                int sunSamplesPerRow = 0;
                for (int x = 0; x < width; x++)
                    if (NeedsSun(x, 0)) sunSamplesPerRow += 16;
                try
                {
                    for (int firstRow = 0; firstRow < height; firstRow += bandHeight)
                    {
                        int lastRow = Math.Min(firstRow + bandHeight, height);
                        int sunSampleCount = 0;
                        for (int y = firstRow; y < lastRow; y++)
                        {
                            sunRowOffsets[y - firstRow] = sunSampleCount;
                            if (NeedsSun(0, y)) sunSampleCount += sunSamplesPerRow;
                        }
                        Parallel.For(firstRow, lastRow, parallelOptions, y =>
                        {
                            for (int x = 0; x < width; x++)
                            for (int sy = 0; sy < 2; sy++)
                            for (int sx = 0; sx < 2; sx++)
                            {
                                int index = ((y - firstRow) * width + x) * 4 + sy * 2 + sx;
                                Vector3 point = Position(x + (sx - 0.5f) * 0.5f, y + (sy - 0.5f) * 0.5f);
                                points[index] = point;
                                normals[index] = polygon.Sample(point).Normal;
                            }
                            int sunOffset = sunRowOffsets[y - firstRow];
                            for (int x = 0; x < width; x++)
                            {
                                if (!NeedsSun(x, y)) continue;
                                for (int py = 0; py < 2; py++)
                                for (int px = 0; px < 2; px++)
                                for (int sy = 0; sy < 2; sy++)
                                for (int sx = 0; sx < 2; sx++)
                                {
                                    int index = sunOffset + (py * 2 + px) * 4 + sy * 2 + sx;
                                    sunPoints[index] = Position(x + (px - 0.5f) * 0.5f + (sx - 0.5f) * 0.25f,
                                        y + (py - 0.5f) * 0.5f + (sy - 0.5f) * 0.25f);
                                }
                                sunOffset += 16;
                            }
                        });
                        int luxelCount = (lastRow - firstRow) * width;
                        scene.BakeDiffuseSamples(points, normals, irradiances, luxelCount * 4, sunIndex,
                            traversal, parallelOptions);
                        if (sunSampleCount > 0)
                            scene.BakeSunSamples(sunPoints, normal, sunVisibility, sunSampleCount, sunIndex,
                                traversal, parallelOptions);
                        Parallel.For(firstRow, lastRow, parallelOptions, y =>
                        {
                            int start = (y - firstRow) * width * 4;
                            int sunStart = sunRowOffsets[y - firstRow];
                            int sunLength = NeedsSun(0, y) ? sunSamplesPerRow : 0;
                            BakeRow(y, points.AsSpan(start, width * 4), normals.AsSpan(start, width * 4),
                                irradiances.AsSpan(start, width * 4), sunPoints.AsSpan(sunStart, sunLength),
                                sunVisibility.AsSpan(sunStart, sunLength));
                        });
                        directLuxels += (long)(lastRow - firstRow) * width;
                        ReportProgress(progress, "Direct lighting", "luxels", directLuxels, totalLuxels, ref directBucket);
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(sunVisibility);
                    ArrayPool<Vector3>.Shared.Return(sunPoints);
                    ArrayPool<Vector3>.Shared.Return(irradiances);
                    ArrayPool<Vector3>.Shared.Return(normals);
                    ArrayPool<Vector3>.Shared.Return(points);
                }
            }
            if (scene.Settings.StitchLightmaps)
                TerrainLightmaps.FilterVisibility(primary, 2 * cursorX, 2 * cursorY, 2 * width, 2 * height);
            // Local-primary masks use local visibility. Only the cached bounce field also needs the Sun.
            bool NeedsSun(int x, int y) => primaryLight == sunIndex ||
                recordDirect && BrushLightingScene.IsDirectCacheLuxel(x, y, width, height);

            void BakeRow(int y, ReadOnlySpan<Vector3> points = default, ReadOnlySpan<Vector3> normals = default,
                ReadOnlySpan<Vector3> baked = default, ReadOnlySpan<Vector3> sunPoints = default,
                ReadOnlySpan<float> bakedSun = default)
            {
                scene.CancellationToken.ThrowIfCancellationRequested();
                int sunOffset = 0;
                for (int x = 0; x < width; x++)
                {
                    bool needsSun = NeedsSun(x, y);
                    Vector3 irradiance = Vector3.Zero, directForBounce = Vector3.Zero;
                    for (int sy = 0; sy < 2; sy++)
                    for (int sx = 0; sx < 2; sx++)
                    {
                        int index = x * 4 + sy * 2 + sx;
                        Vector3 point = baked.IsEmpty
                            ? Position(x + (sx - 0.5f) * 0.5f, y + (sy - 0.5f) * 0.5f)
                            : points[index];
                        Vector3 sampleNormal = baked.IsEmpty ? polygon.Sample(point).Normal : normals[index];
                        Vector3 direct = baked.IsEmpty
                            ? scene.DiffuseIrradiance(point, sampleNormal, sunIndex)
                            : baked[index];
                        directForBounce += direct;
                        irradiance += scene.SecondaryIrradiance(point, sampleNormal, direct, primaryLight, sunIndex);
                    }
                    // Filter irradiance in linear light, before the native square-root encoding.
                    irradiance *= 0.25f;
                    directForBounce *= 0.25f;
                    int upper = ((cursorY + y) * GfxLightmapCodec.SecondaryWidth + cursorX + x) * 4;
                    int lower = upper + GfxLightmapCodec.SecondaryWidth * GfxLightmapCodec.SecondaryPlaneHeight * 4;
                    // Native lm_* reconstructs upper.rgb * normal.z plus lower.rgb *
                    // directional weight, then squares the result. Only the assigned
                    // primary's direct term is separate; other direct light and bounce
                    // remain in secondary RGB. The directional term is empty.
                    secondary[upper] = EncodeIrradiance(irradiance.X);
                    secondary[upper + 1] = EncodeIrradiance(irradiance.Y);
                    secondary[upper + 2] = EncodeIrradiance(irradiance.Z);
                    secondary[upper + 3] = secondary[lower + 3] = 128;
                    float totalSunVisibility = 0;
                    for (int py = 0; py < 2; py++)
                    for (int px = 0; px < 2; px++)
                    {
                        float visibility = 0, sunVisibility = 0;
                        for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                        {
                            Vector3 sample = needsSun && !bakedSun.IsEmpty
                                ? sunPoints[sunOffset]
                                : Position(x + (px - 0.5f) * 0.5f + (sx - 0.5f) * 0.25f,
                                    y + (py - 0.5f) * 0.5f + (sy - 0.5f) * 0.25f);
                            float sun = 0;
                            if (needsSun)
                            {
                                sun = bakedSun.IsEmpty ? scene.SunVisibility(sample, normal, sunIndex) : bakedSun[sunOffset++];
                                sunVisibility += sun;
                            }
                            visibility += primaryLight == sunIndex ? sun : scene.PrimaryVisibility(sample, normal, primaryLight);
                        }
                        totalSunVisibility += sunVisibility;
                        int offset = ((cursorY + y) * 2 + py) * GfxLightmapCodec.PrimaryWidth + (cursorX + x) * 2 + px;
                        primary[offset] = (byte)Math.Clamp(MathF.Round(visibility * 0.25f * 255), 0, 255);
                    }
                    if (recordDirect && BrushLightingScene.IsDirectCacheLuxel(x, y, width, height))
                        scene.RecordDirectLuxel(faceIndex, x, y, directForBounce, totalSunVisibility / 16);
                }
            }

            Vector3 Position(float x, float y) => layout.Position(x, y);
        }
        progress?.Report($"Direct lighting complete: {directLuxels}/{totalLuxels} luxels.");
        Flush();
        scene.FreezeDirectFaces();
        progress?.Report($"Bounced lighting: 0/{totalLuxels} luxels completed.");
        long bouncedLuxels = 0;
        int bounceBucket = 0;
        foreach (FaceLayout layout in faceLayouts)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            byte[] page = rawPages[layout.Page].Secondary;
            if (traversal is null ||
                layout.Width * layout.Height * BrushLightingScene.IndirectRaysPerLuxel < WebGpuRayTraversal.MaximumRayCount)
            {
                Parallel.For(0, layout.Height, parallelOptions, y =>
                {
                    for (int x = 0; x < layout.Width; x++)
                    {
                        Vector3 point = layout.Position(x, y);
                        AddIndirect(layout, x, y,
                            scene.IndirectIrradiance(point, layout.Polygon.Sample(point).Normal,
                                layout.Polygon.SunPrimaryLightIndex), page);
                    }
                });
                bouncedLuxels += (long)layout.Width * layout.Height;
                ReportProgress(progress, "Bounced lighting", "luxels", bouncedLuxels, totalLuxels, ref bounceBucket);
            }
            else
            {
                int bandHeight = GpuBandHeight(layout.Width, layout.Height);
                int capacity = layout.Width * Math.Min(bandHeight, layout.Height);
                var points = ArrayPool<Vector3>.Shared.Rent(capacity);
                var normals = ArrayPool<Vector3>.Shared.Rent(capacity);
                var irradiances = ArrayPool<Vector3>.Shared.Rent(capacity);
                try
                {
                    for (int firstRow = 0; firstRow < layout.Height; firstRow += bandHeight)
                    {
                        int lastRow = Math.Min(firstRow + bandHeight, layout.Height);
                        Parallel.For(firstRow, lastRow, parallelOptions, y =>
                        {
                            for (int x = 0; x < layout.Width; x++)
                            {
                                int index = (y - firstRow) * layout.Width + x;
                                Vector3 point = layout.Position(x, y);
                                points[index] = point;
                                normals[index] = layout.Polygon.Sample(point).Normal;
                            }
                        });
                        scene.BakeDiffuseSamples(points, normals, irradiances,
                            (lastRow - firstRow) * layout.Width, layout.Polygon.SunPrimaryLightIndex,
                            traversal, parallelOptions, indirectOnly: true);
                        Parallel.For(firstRow, lastRow, parallelOptions, y =>
                        {
                            for (int x = 0; x < layout.Width; x++)
                                AddIndirect(layout, x, y,
                                    irradiances[(y - firstRow) * layout.Width + x], page);
                        });
                        bouncedLuxels += (long)(lastRow - firstRow) * layout.Width;
                        ReportProgress(progress, "Bounced lighting", "luxels", bouncedLuxels, totalLuxels, ref bounceBucket);
                    }
                }
                finally
                {
                    ArrayPool<Vector3>.Shared.Return(irradiances);
                    ArrayPool<Vector3>.Shared.Return(normals);
                    ArrayPool<Vector3>.Shared.Return(points);
                }
            }
        }
        progress?.Report($"Bounced lighting complete: {bouncedLuxels}/{totalLuxels} luxels.");
        if (traversal?.FailureReason is { } failureReason)
            progress?.Report($"Lighting acceleration failed; remaining ray queries used CPU: {failureReason}");
        if (scene.Settings.StitchLightmaps)
        {
            TerrainLightmaps.Stitch(rawPages, scene.Polygons.Select((polygon, face) => (polygon, face))
                .Where(pair => pair.polygon.LightmapSize.HasValue && pair.polygon.Vertices.Length == 3 &&
                    faceIndices[pair.face] < rawPages.Count)
                .Select(pair => new LightmapChartFace(pair.polygon.Material, pair.polygon.Vertices,
                    pair.polygon.Normal, faceUvs[pair.face], faceIndices[pair.face],
                    scene.PrimaryLightForFace(pair.face))), scene.Settings, scene.CancellationToken);
            BrushLightmaps.Stitch(rawPages, scene.Polygons.Select((polygon, face) => (polygon, face))
                .Where(pair => !pair.polygon.LightmapSize.HasValue && pair.polygon.ModelIndex == 0 &&
                    faceIndices[pair.face] < rawPages.Count && !scene.IsWater(pair.face))
                .Select(pair => new LightmapChartFace(pair.polygon.Material, pair.polygon.Vertices,
                    pair.polygon.Normal, faceUvs[pair.face], faceIndices[pair.face],
                    scene.PrimaryLightForFace(pair.face))), scene.CancellationToken);
        }
        progress?.Report($"Lightmap packing: 0/{rawPages.Count} pages completed.");
        int packingBucket = 0;
        for (int page = 0; page < rawPages.Count; page++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            var (rawPrimary, rawSecondary) = rawPages[page];
            lightmaps.Add(GfxLightmapCodec.Create(page, rawPrimary, rawSecondary));
            rawPages[page] = ([], []);
            ReportProgress(progress, "Lightmap packing", "pages", page + 1, rawPages.Count, ref packingBucket);
        }
        progress?.Report($"Lightmap packing complete: {rawPages.Count}/{rawPages.Count} pages.");
        return (lightmaps, faceUvs, faceIndices);

        void Flush()
        {
            if (rawPages.Count >= scene.Settings.LightmapPages)
                throw new NotSupportedException($"The baked world exceeds the {scene.Settings.LightmapPages}-page lightmap budget.");
            if (scene.HasPrimaryLocalLights) PrimaryLocalLightProfile.WriteLookupRow(secondary);
            rawPages.Add((primary, secondary));
        }
    }

    private static void AddIndirect(FaceLayout layout, int x, int y, Vector3 bounce, byte[] secondary)
    {
        if (bounce == Vector3.Zero) return;
        int upper = ((layout.AtlasY + y) * GfxLightmapCodec.SecondaryWidth + layout.AtlasX + x) * 4;
        // The direct term has already been quantized into native sqrt encoding.
        // Decode its current linear value, add one bounce, then encode once.
        secondary[upper] = EncodeIrradiance(DecodeIrradiance(secondary[upper]) + bounce.X);
        secondary[upper + 1] = EncodeIrradiance(DecodeIrradiance(secondary[upper + 1]) + bounce.Y);
        secondary[upper + 2] = EncodeIrradiance(DecodeIrradiance(secondary[upper + 2]) + bounce.Z);
    }

    private static float DecodeIrradiance(byte value)
    {
        float linear = value / 255f;
        return linear * linear;
    }

    private sealed record FaceLayout(int Page, int AtlasX, int AtlasY, int Width, int Height,
        MapRenderSurface Polygon, Vector3 Anchor, Vector3 UAxis, Vector3 VAxis, Vector2 Minimum, float LuxelSize)
    {
        internal Vector3 Position(float x, float y)
        {
            Vector3 point = Anchor + UAxis * (Minimum.X + (x - Border) * LuxelSize) +
                VAxis * (Minimum.Y + (y - Border) * LuxelSize);
            return Polygon.ClampToPolygon(point);
        }
    }

    private readonly record struct AtlasPlacement(int Page, int X, int Y, int Width, int Height);

    private static float[] ChooseLuxelSizes(BrushLightingScene scene, Vector2[][] faceUvs,
        out AtlasPlacement?[] placements, out long totalLuxels)
    {
        // Project once into the UV arrays. Baking normalizes them in place after placement.
        var spans = new Vector2[scene.Polygons.Count];
        for (int i = 0; i < spans.Length; i++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            MapRenderSurface polygon = scene.Polygons[i];
            faceUvs[i] = new Vector2[polygon.Vertices.Length];
            if (!scene.IsSky(i) && !scene.IsWater(i))
                spans[i] = Project(polygon, faceUvs[i]);
        }

        var sizes = new float[spans.Length];
        placements = new AtlasPlacement?[spans.Length];
        if (PlanAtlas(scene, spans, 1, 1, sizes, placements) > scene.Settings.LightmapPages)
            CoarsenAtlas(scene, spans, sizes, placements);
        totalLuxels = 0;
        foreach (var placement in placements)
            if (placement is { } tile) totalLuxels += (long)tile.Width * tile.Height;
        return sizes;
    }

    private static void CoarsenAtlas(BrushLightingScene scene, Vector2[] spans, float[] sizes, AtlasPlacement?[] tiles)
    {
        // Preserve authored terrain density until every brush is at its minimum resolution.
        float brushScale = 1, authoredScale = 1;
        if (!Fit(ref brushScale, authored: false) && !Fit(ref authoredScale, authored: true))
            throw new NotSupportedException($"The baked world exceeds the {scene.Settings.LightmapPages}-page lightmap budget even at minimum lightmap density.");

        bool Fit(ref float scale, bool authored)
        {
            float maximum = MaximumScale(scene, spans, authored);
            float lower = 1;
            while (scale < maximum)
            {
                lower = scale;
                scale = MathF.Min(scale * 2, maximum);
                if (!Fits(scale)) continue;
                bool lastFits = true;
                for (int iteration = 0; iteration < 24; iteration++)
                {
                    float middle = lower + (scale - lower) * 0.5f;
                    if (middle == lower || middle == scale) break;
                    lastFits = Fits(middle);
                    if (lastFits) scale = middle;
                    else lower = middle;
                }
                // A failed trial overwrites the shared buffers with its own layout.
                return lastFits || Fits(scale);
            }
            return false;

            bool Fits(float candidate) => PlanAtlas(scene, spans,
                authored ? brushScale : candidate, authored ? candidate : 1, sizes, tiles) <= scene.Settings.LightmapPages;
        }
    }

    private static void ReportProgress(IProgress<string>? progress, string stage, string unit,
        long completed, long total, ref int lastBucket)
    {
        if (progress is null || total == 0) return;
        int bucket = (int)(completed * 20 / total);
        if (bucket <= lastBucket || bucket >= 20) return;
        lastBucket = bucket;
        progress.Report($"{stage}: {completed}/{total} {unit} completed ({completed * 100 / total}%).");
    }

    private static float MaximumScale(BrushLightingScene scene, Vector2[] spans, bool authored)
    {
        float result = 1;
        for (int faceIndex = 0; faceIndex < scene.Polygons.Count; faceIndex++)
        {
            MapRenderSurface surface = scene.Polygons[faceIndex];
            if (scene.IsSky(faceIndex) || scene.IsWater(faceIndex) || surface.LightmapSize.HasValue != authored) continue;
            float baseline = surface.LightmapSize ?? BrushLuxelSize;
            float scale = MathF.Max(spans[faceIndex].X, spans[faceIndex].Y) / baseline;
            result = MathF.Max(result, float.IsFinite(scale) ? scale : float.MaxValue);
        }
        return result < float.MaxValue ? MathF.BitIncrement(result) : result;
    }

    private static int PlanAtlas(BrushLightingScene scene, Vector2[] spans,
        float brushScale, float authoredScale, float[] luxelSizes, AtlasPlacement?[] tiles)
    {
        int usableHeight = GfxLightmapCodec.SecondaryPlaneHeight - (scene.HasPrimaryLocalLights ? 1 : 0);
        for (int faceIndex = 0; faceIndex < scene.Polygons.Count; faceIndex++)
        {
            if (scene.IsSky(faceIndex) || scene.IsWater(faceIndex)) continue;
            MapRenderSurface surface = scene.Polygons[faceIndex];
            float requestedSize = (surface.LightmapSize ?? BrushLuxelSize) *
                (surface.LightmapSize.HasValue ? authoredScale : brushScale);
            if (!float.IsFinite(requestedSize)) requestedSize = float.MaxValue;
            float luxelSize = MathF.Max(requestedSize,
                MathF.Max(spans[faceIndex].X / (GfxLightmapCodec.SecondaryWidth - 1 - Border * 2),
                    spans[faceIndex].Y / (usableHeight - 1 - Border * 2)));
            while (TileLength(spans[faceIndex].X, luxelSize) > GfxLightmapCodec.SecondaryWidth ||
                   TileLength(spans[faceIndex].Y, luxelSize) > usableHeight)
                luxelSize = MathF.BitIncrement(luxelSize);
            luxelSizes[faceIndex] = luxelSize;
            tiles[faceIndex] = new AtlasPlacement(0, 0, 0, TileLength(spans[faceIndex].X, luxelSize),
                TileLength(spans[faceIndex].Y, luxelSize));
        }

        // Both packers preserve tile dimensions and overwrite only the placement.
        int pages = PackShelf(tiles, usableHeight, scene.Settings.LightmapPages);
        return pages <= scene.Settings.LightmapPages ? pages : PackSkyline(tiles, usableHeight, scene.Settings.LightmapPages);
    }

    private static int PackShelf(AtlasPlacement?[] tiles, int usableHeight, int pageBudget)
    {
        int page = 0, cursorX = 0, cursorY = 0, rowHeight = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            if (tiles[i] is not { } tile) continue;
            int width = tile.Width, height = tile.Height;
            if (cursorX + width > GfxLightmapCodec.SecondaryWidth)
            {
                cursorX = 0;
                cursorY += rowHeight;
                rowHeight = 0;
            }
            if (cursorY + height > usableHeight)
            {
                if (++page >= pageBudget) return page + 1;
                cursorX = cursorY = rowHeight = 0;
            }
            tiles[i] = new AtlasPlacement(page, cursorX, cursorY, width, height);
            cursorX += width;
            rowHeight = Math.Max(rowHeight, height);
        }
        return page + 1;
    }

    private static int PackSkyline(AtlasPlacement?[] tiles, int usableHeight, int pageBudget)
    {
        int page = 0;
        var heights = new int[GfxLightmapCodec.SecondaryWidth];
        for (int i = 0; i < tiles.Length; i++)
        {
            if (tiles[i] is not { } tile) continue;
            int bestX = -1, bestY = usableHeight - tile.Height + 1;
            for (int x = 0; x <= heights.Length - tile.Width;)
            {
                // Every start through the rightmost peak still covers it. Jump
                // past that column to find the next strictly lower placement.
                int y = -1, peak = x;
                for (int column = x + tile.Width - 1; column >= x; column--)
                {
                    int height = heights[column];
                    if (height <= y) continue;
                    y = height;
                    peak = column;
                    if (y >= bestY) break;
                }
                if (y < bestY)
                {
                    bestX = x;
                    bestY = y;
                    if (y == 0) break;
                }
                x = peak + 1;
            }
            if (bestX < 0)
            {
                if (++page >= pageBudget) return page + 1;
                Array.Clear(heights);
                bestX = bestY = 0;
            }
            tiles[i] = new AtlasPlacement(page, bestX, bestY, tile.Width, tile.Height);
            heights.AsSpan(bestX, tile.Width).Fill(bestY + tile.Height);
        }
        return page + 1;
    }

    private static int TileLength(float span, float luxelSize) =>
        checked((int)MathF.Ceiling(span / luxelSize) + 1 + Border * 2);

    private static Vector2 Project(MapRenderSurface polygon, Vector2[] coordinates)
    {
        Vector3 anchor = polygon.Vertices[0];
        Vector3 uAxis = Vector3.Normalize(polygon.Vertices[1] - anchor);
        Vector3 vAxis = Vector3.Normalize(Vector3.Cross(polygon.Normal, uAxis));
        Vector2 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        for (int i = 0; i < coordinates.Length; i++)
        {
            Vector3 relative = polygon.Vertices[i] - anchor;
            Vector2 projected = new(Vector3.Dot(relative, uAxis), Vector3.Dot(relative, vAxis));
            coordinates[i] = projected;
            minimum = Vector2.Min(minimum, projected);
            maximum = Vector2.Max(maximum, projected);
        }
        return maximum - minimum;
    }

    private static byte EncodeIrradiance(float value)
    {
        if (!float.IsFinite(value) || value < 0)
            throw new NotSupportedException("Calculated diffuse lighting exceeds the native lightmap's encoded range.");
        return (byte)MathF.Round(255 * MathF.Sqrt(Math.Clamp(value, 0, 1)));
    }
}
