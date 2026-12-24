using System.Collections;
using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Codecs.GfxMap;
using IW4.Render.WebGpu;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal static class BrushLightGridCompiler
{
    internal static GfxLightGrid BakeLightGrid(BrushLightingScene scene, WebGpuRayTraversal? traversal,
        IReadOnlyList<MapBrush> lightGridVolumes, IProgress<string>? progress = null)
    {
        var mins = new ushort[3];
        var maxs = new ushort[3];
        List<(ushort X, ushort Y, ushort BaseZ, byte Depth)>? volumeColumns = null;
        List<Vector3>? volumePoints = null;
        BitArray? volumeSamples = null;
        if (lightGridVolumes.Count > 0)
            (volumeColumns, volumePoints, volumeSamples) = SelectVolumeSamples(
                lightGridVolumes, mins, maxs, scene.CancellationToken);
        else
        {
            for (int axis = 0; axis < 3; axis++)
            {
                int spacing = axis == 2 ? GfxLightGridCodec.VerticalSpacing : GfxLightGridCodec.HorizontalSpacing;
                float minimum = (scene.Minimum[axis] - GfxLightGridCodec.CoordinateOrigin) / spacing;
                float maximum = (scene.Maximum[axis] - GfxLightGridCodec.CoordinateOrigin) / spacing;
                if (minimum < 1 || maximum > ushort.MaxValue - 1)
                    throw new NotSupportedException("The brush bounds exceed the native light-grid coordinate range.");
                mins[axis] = checked((ushort)(MathF.Floor(minimum) - 1));
                maxs[axis] = checked((ushort)(MathF.Ceiling(maximum) + 1));
            }
        }
        // Entries and row entry offsets are 32-bit. Only the color references
        // are ushort; staged maps must retain a full grid beyond 65535 samples.
        long entryCount = volumePoints?.Count ??
            (long)(maxs[0] - mins[0] + 1) * (maxs[1] - mins[1] + 1) * (maxs[2] - mins[2] + 1);
        bool useFallback = volumePoints is null && entryCount > ushort.MaxValue &&
            scene.SunCount == 1 && !scene.HasPrimaryLocalLights;
        if (volumePoints is null && !useFallback) entryCount = GfxLightGridCodec.DenseEntryCount(mins, maxs);
        progress?.Report(useFallback
            ? "Light grid: preparing oversized-map fallback."
            : $"Light grid: 0/{entryCount} entries completed.");
        Vector3 sceneCenter = (scene.Minimum + scene.Maximum) * 0.5f;
        // Reuse scratch for every sample; only unique encoded colors need heap storage.
        Span<Vector3> irradiance = stackalloc Vector3[GfxLightGridCodec.SampleDirections.Count];
        Span<byte> rgb = stackalloc byte[GfxLightGridColors.SerializedSize];
        byte centerPrimary = scene.SunCount > 1 ? scene.PrimaryLightAt(sceneCenter) : (byte)1;
        scene.DiffuseIrradianceDirections(sceneCenter, irradiance, centerPrimary);
        Encode(irradiance, rgb);
        var centerColor = new GfxLightGridColors(rgb.ToArray());
        if (useFallback || entryCount == 0)
        {
            progress?.Report(entryCount == 0
                ? "Light grid complete: no lattice points lie inside the authored volumes."
                : "Light grid complete: oversized map uses the scene-center fallback; no grid entries baked.");
            return CreateFallbackLightGrid(centerColor, scene.SunCount);
        }
        byte[]? primaryOwners = null;
        BitArray? solidBits = null;
        if (scene.HasPrimaryLocalLights)
        {
            if (volumePoints is null)
                primaryOwners = SelectPrimaryOwners(scene, mins, maxs, checked((int)entryCount), out solidBits);
            else
                primaryOwners = SelectPrimaryOwnersSparse(scene, volumePoints,
                    volumeSamples ?? throw new InvalidOperationException("Volume samples are missing their occupancy mask."),
                    out solidBits);
        }
        var entries = new List<GfxLightGridEntry>(checked((int)entryCount));
        var black = new byte[GfxLightGridColors.SerializedSize];
        var colors = new List<GfxLightGridColors>
        {
            new(black),
            centerColor
        };
        var colorIndices = new Dictionary<string, ushort>(StringComparer.Ordinal);
        colorIndices[Convert.ToHexString(black)] = 0;
        colorIndices[Convert.ToHexString(rgb)] = 1;
        var colorLookup = colorIndices.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> key = stackalloc char[GfxLightGridColors.SerializedSize * 2];
        Span<byte> keyedRgb = stackalloc byte[GfxLightGridColors.SerializedSize];
        int discardedBits = 0;
        long completedEntries = 0;
        int lastBucket = 0;
        const int batchCapacity = 512;
        int depth = maxs[2] - mins[2] + 1;
        int columns = maxs[1] - mins[1] + 1;
        int sampleDirections = GfxLightGridCodec.SampleDirections.Count;
        var points = new Vector3[batchCapacity];
        var activePoints = new Vector3[batchCapacity];
        var activePrimaryIndices = new byte[batchCapacity];
        var activeIndex = new int[batchCapacity];
        var solid = new bool[batchCapacity];
        var activeIrradiance = new Vector3[batchCapacity * sampleDirections];
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = scene.CancellationToken,
            MaxDegreeOfParallelism = Environment.ProcessorCount > 2
                ? Environment.ProcessorCount - 1 : Environment.ProcessorCount
        };
        for (long first = 0; first < entryCount; first += batchCapacity)
        {
            int batchCount = (int)Math.Min(batchCapacity, entryCount - first);
            int activeCount = 0;
            for (int sample = 0; sample < batchCount; sample++)
            {
                int index = checked((int)(first + sample));
                Vector3 point = volumePoints is null
                    ? GridPoint(mins[0] + index / (columns * depth),
                        mins[1] + index / depth % columns, mins[2] + index % depth)
                    : volumePoints[index];
                points[sample] = point;
                solid[sample] = volumeSamples is not null && !volumeSamples[index] || (solidBits is null
                    ? scene.IsInsideSolid(point)
                    : solidBits[index]);
                if (solid[sample]) continue;
                activeIndex[sample] = activeCount;
                activePoints[activeCount] = point;
                activePrimaryIndices[activeCount] = primaryOwners?[index] ?? scene.PrimaryLightAt(point);
                activeCount++;
            }
            if (activeCount > 0)
                scene.BakeLightGridSamples(activePoints, activePrimaryIndices, activeIrradiance, activeCount,
                    traversal, parallelOptions);
            for (int sample = 0; sample < batchCount; sample++)
            {
                scene.CancellationToken.ThrowIfCancellationRequested();
                if (solid[sample])
                {
                    entries.Add(volumeSamples is not null && !volumeSamples[checked((int)(first + sample))]
                        ? new GfxLightGridEntry(1, 0, 0)
                        : new GfxLightGridEntry(0, 0, 1));
                    ReportEntryProgress();
                    continue;
                }
                Vector3 point = points[sample];
                int active = activeIndex[sample];
                byte primaryLight = activePrimaryIndices[active];
                Encode(activeIrradiance.AsSpan(active * sampleDirections, sampleDirections), rgb);
                WriteKey(rgb, discardedBits, keyedRgb, key);
                if (!colorLookup.TryGetValue(key, out ushort colorIndex))
                {
                    if (colors.Count > ushort.MaxValue)
                    {
                        (colors, colorIndices, discardedBits) = ReducePalette(colors, entries, discardedBits);
                        colorLookup = colorIndices.GetAlternateLookup<ReadOnlySpan<char>>();
                        WriteKey(rgb, discardedBits, keyedRgb, key);
                        progress?.Report($"Light grid palette: {colors.Count} colors; {discardedBits} low bits discarded per RGB component.");
                    }
                    if (!colorLookup.TryGetValue(key, out colorIndex))
                    {
                        colorIndex = checked((ushort)colors.Count);
                        colors.Add(new GfxLightGridColors(rgb.ToArray()));
                        colorIndices.Add(new string(key), colorIndex);
                    }
                }
                byte visiblePrimary = scene.PrimaryVisibility(point, Vector3.Zero, primaryLight) > 0
                    ? primaryLight
                    : scene.SunCount > 1 && primaryLight > 0 && primaryLight <= scene.SunCount
                        ? checked((byte)(255 - scene.SunCount + primaryLight))
                        : (byte)0;
                entries.Add(new GfxLightGridEntry(colorIndex, visiblePrimary, 0));
                ReportEntryProgress();
            }
        }
        // Canonical BSP export omits the final linker-generated row. Keep that
        // row separate from the authored Colors[1] used by native fallback sampling.
        colors.Add(GfxLightGridCodec.CreateDefault());
        GfxLightGrid grid = volumeColumns is null
            ? GfxLightGridCodec.CreateDenseGrid(mins, maxs, entries, colors, scene.SunCount)
            : GfxLightGridCodec.CreateSparseGrid(mins, maxs, volumeColumns, entries, colors, scene.SunCount);
        progress?.Report($"Light grid complete: {completedEntries}/{entryCount} entries.");
        return grid;

        void ReportEntryProgress()
        {
            completedEntries++;
            if (progress is null) return;
            int bucket = (int)(completedEntries * 20 / entryCount);
            if (bucket <= lastBucket || bucket >= 20) return;
            lastBucket = bucket;
            progress.Report($"Light grid: {completedEntries}/{entryCount} entries completed ({completedEntries * 100 / entryCount}%).");
        }
    }

    private static (List<(ushort X, ushort Y, ushort BaseZ, byte Depth)> Columns,
        List<Vector3> Points, BitArray Included) SelectVolumeSamples(
        IReadOnlyList<MapBrush> volumes, ushort[] mins, ushort[] maxs, CancellationToken cancellationToken)
    {
        var occupied = new Dictionary<(ushort X, ushort Y), List<(ushort First, ushort Last)>>();
        foreach (MapBrush volume in volumes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BrushGeometry.Validate(volume);
            var (minimum, maximum) = volume.GetBounds();
            var first = new int[3];
            var last = new int[3];
            for (int axis = 0; axis < 3; axis++)
            {
                int spacing = axis == 2 ? GfxLightGridCodec.VerticalSpacing : GfxLightGridCodec.HorizontalSpacing;
                double lower = ((double)minimum[axis] - GfxLightGridCodec.CoordinateOrigin) / spacing;
                double upper = ((double)maximum[axis] - GfxLightGridCodec.CoordinateOrigin) / spacing;
                if (lower < 0 || upper > ushort.MaxValue)
                    throw new NotSupportedException("A light-grid volume exceeds the native coordinate range.");
                first[axis] = checked((int)Math.Ceiling(lower));
                last[axis] = checked((int)Math.Floor(upper));
            }
            if (Enumerable.Range(0, 3).Any(axis => first[axis] > last[axis]))
                continue;
            var planes = volume.Faces.Select(face => (Normal: face.Normal, Anchor: face.A)).ToArray();
            var edges = volume.GetPolygons().SelectMany(polygon =>
                Enumerable.Range(0, polygon.Vertices.Length).Select(index =>
                    (A: polygon.Vertices[index], B: polygon.Vertices[(index + 1) % polygon.Vertices.Length])))
                .ToArray();
            for (int x = first[0]; x <= last[0]; x++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double worldX = GfxLightGridCodec.CoordinateOrigin +
                    (double)x * GfxLightGridCodec.HorizontalSpacing;
                double yMinimum = double.PositiveInfinity, yMaximum = double.NegativeInfinity;
                foreach (var (a, b) in edges)
                {
                    if (worldX < Math.Min(a.X, b.X) - BrushGeometry.PlaneTolerance ||
                        worldX > Math.Max(a.X, b.X) + BrushGeometry.PlaneTolerance)
                        continue;
                    if (Math.Abs(a.X - b.X) < 0.000001)
                    {
                        yMinimum = Math.Min(yMinimum, Math.Min(a.Y, b.Y));
                        yMaximum = Math.Max(yMaximum, Math.Max(a.Y, b.Y));
                    }
                    else
                    {
                        double fraction = (worldX - a.X) / (b.X - a.X);
                        double worldY = a.Y + fraction * (b.Y - a.Y);
                        yMinimum = Math.Min(yMinimum, worldY);
                        yMaximum = Math.Max(yMaximum, worldY);
                    }
                }
                if (!double.IsFinite(yMinimum)) continue;
                int firstY = Math.Max(first[1], (int)Math.Ceiling(
                    (yMinimum - GfxLightGridCodec.CoordinateOrigin - BrushGeometry.PlaneTolerance) /
                    GfxLightGridCodec.HorizontalSpacing));
                int lastY = Math.Min(last[1], (int)Math.Floor(
                    (yMaximum - GfxLightGridCodec.CoordinateOrigin + BrushGeometry.PlaneTolerance) /
                    GfxLightGridCodec.HorizontalSpacing));
                for (int y = firstY; y <= lastY; y++)
                {
                    double worldY = GfxLightGridCodec.CoordinateOrigin +
                        (double)y * GfxLightGridCodec.HorizontalSpacing;
                    double zMinimum = minimum.Z, zMaximum = maximum.Z;
                    foreach (var (normal, anchor) in planes)
                    {
                        double projected = normal.X * (worldX - anchor.X) +
                            normal.Y * (worldY - anchor.Y);
                        if (Math.Abs(normal.Z) < 0.000001)
                        {
                            if (projected > BrushGeometry.PlaneTolerance)
                            {
                                zMinimum = double.PositiveInfinity;
                                break;
                            }
                            continue;
                        }
                        double boundary = anchor.Z +
                            (BrushGeometry.PlaneTolerance - projected) / normal.Z;
                        if (normal.Z > 0) zMaximum = Math.Min(zMaximum, boundary);
                        else zMinimum = Math.Max(zMinimum, boundary);
                    }
                    if (zMinimum > zMaximum) continue;
                    int firstZ = Math.Max(first[2], (int)Math.Ceiling(
                        (zMinimum - GfxLightGridCodec.CoordinateOrigin) / GfxLightGridCodec.VerticalSpacing));
                    int lastZ = Math.Min(last[2], (int)Math.Floor(
                        (zMaximum - GfxLightGridCodec.CoordinateOrigin) / GfxLightGridCodec.VerticalSpacing));
                    bool Inside(int z) => !planes.Any(plane => BrushGeometry.Dot(plane.Normal,
                        GridPoint(x, y, z) - plane.Anchor) > BrushGeometry.PlaneTolerance);
                    while (firstZ <= lastZ && !Inside(firstZ)) firstZ++;
                    while (lastZ >= firstZ && !Inside(lastZ)) lastZ--;
                    if (firstZ > lastZ) continue;
                    var key = ((ushort)x, (ushort)y);
                    if (!occupied.TryGetValue(key, out List<(ushort First, ushort Last)>? intervals))
                        occupied.Add(key, intervals = []);
                    intervals.Add(((ushort)firstZ, (ushort)lastZ));
                }
            }
        }

        foreach (List<(ushort First, ushort Last)> intervals in occupied.Values)
        {
            intervals.Sort((a, b) => a.First.CompareTo(b.First));
            int merged = 0;
            for (int interval = 1; interval < intervals.Count; interval++)
            {
                var current = intervals[merged];
                var next = intervals[interval];
                if (next.First <= current.Last + 1)
                    intervals[merged] = (current.First, next.Last > current.Last ? next.Last : current.Last);
                else
                    intervals[++merged] = next;
            }
            intervals.RemoveRange(merged + 1, intervals.Count - merged - 1);
        }
        var columns = new List<(ushort X, ushort Y, ushort BaseZ, byte Depth)>(occupied.Count);
        var points = new List<Vector3>();
        var included = new BitArray(0);
        if (occupied.Count == 0) return (columns, points, included);
        mins[0] = occupied.Keys.Min(key => key.X);
        mins[1] = occupied.Keys.Min(key => key.Y);
        mins[2] = occupied.Values.Min(values => values[0].First);
        maxs[0] = occupied.Keys.Max(key => key.X);
        maxs[1] = occupied.Keys.Max(key => key.Y);
        maxs[2] = occupied.Values.Max(values => values[^1].Last);
        long entryCount = occupied.Values.Sum(values => (long)values[^1].Last - values[0].First + 1);
        if (entryCount > int.MaxValue)
            throw new NotSupportedException("The light-grid volume entries exceed the supported array size.");
        foreach (List<(ushort First, ushort Last)> intervals in occupied.Values)
            if (intervals[^1].Last - intervals[0].First + 1 > byte.MaxValue)
                throw new NotSupportedException("A light-grid volume column exceeds the native 255-sample vertical run.");
        foreach (var key in occupied.Keys.OrderBy(key => key.X).ThenBy(key => key.Y))
        {
            List<(ushort First, ushort Last)> intervals = occupied[key];
            ushort firstZ = intervals[0].First, lastZ = intervals[^1].Last;
            int depth = lastZ - firstZ + 1;
            columns.Add((key.X, key.Y, firstZ, (byte)depth));
        }
        if (GfxLightGridCodec.ValidateSparseGridLayout(mins, maxs, columns) != entryCount)
            throw new InvalidDataException("Light-grid volume entries do not match their sparse columns.");
        points.Capacity = (int)entryCount;
        included.Length = (int)entryCount;
        int index = 0;
        foreach (var column in columns)
        {
            List<(ushort First, ushort Last)> intervals = occupied[(column.X, column.Y)];
            int intervalIndex = 0;
            for (int z = column.BaseZ; z < column.BaseZ + column.Depth; z++)
            {
                points.Add(GridPoint(column.X, column.Y, z));
                while (intervalIndex + 1 < intervals.Count && z > intervals[intervalIndex].Last)
                    intervalIndex++;
                included[index++] = z >= intervals[intervalIndex].First && z <= intervals[intervalIndex].Last;
            }
        }
        return (columns, points, included);
    }

    private static byte[] SelectPrimaryOwnersSparse(BrushLightingScene scene,
        IReadOnlyList<Vector3> points, BitArray included, out BitArray solidBits)
    {
        var owners = new byte[points.Count];
        solidBits = new BitArray(points.Count);
        var localOwners = new HashSet<(int X, int Y, int Z)>();
        for (int index = 0; index < points.Count; index++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            if (!included[index] || scene.IsInsideSolid(points[index]))
            {
                solidBits[index] = true;
                continue;
            }
            owners[index] = scene.PrimaryLightAt(points[index]);
            if (owners[index] > scene.SunCount)
                localOwners.Add(GridCoordinates(points[index]));
        }
        for (int index = 0; index < points.Count; index++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            if (solidBits[index] || owners[index] == 0 || owners[index] > scene.SunCount)
                continue;
            if (HasLocalNeighbor(GridCoordinates(points[index])))
                owners[index] = 0;
        }
        return owners;

        bool HasLocalNeighbor((int X, int Y, int Z) point)
        {
            for (int x = point.X - 1; x <= point.X + 1; x++)
            for (int y = point.Y - 1; y <= point.Y + 1; y++)
            for (int z = point.Z - 1; z <= point.Z + 1; z++)
                if (localOwners.Contains((x, y, z))) return true;
            return false;
        }
    }

    private static (int X, int Y, int Z) GridCoordinates(Vector3 point) =>
        ((int)((point.X - GfxLightGridCodec.CoordinateOrigin) / GfxLightGridCodec.HorizontalSpacing),
            (int)((point.Y - GfxLightGridCodec.CoordinateOrigin) / GfxLightGridCodec.HorizontalSpacing),
            (int)((point.Z - GfxLightGridCodec.CoordinateOrigin) / GfxLightGridCodec.VerticalSpacing));

    private static void WriteKey(ReadOnlySpan<byte> rgb, int discardedBits, Span<byte> keyedRgb, Span<char> key)
    {
        for (int index = 0; index < rgb.Length; index++)
            keyedRgb[index] = (byte)(rgb[index] >> discardedBits);
        Convert.TryToHexString(keyedRgb, key, out _);
    }

    private static (List<GfxLightGridColors> Colors, Dictionary<string, ushort> Indices, int DiscardedBits) ReducePalette(
        List<GfxLightGridColors> colors, List<GfxLightGridEntry> entries, int previousBits)
    {
        const int targetCount = (ushort.MaxValue + 1) * 3 / 4;
        for (int bits = previousBits + 1; bits <= 8; bits++)
        {
            var reduced = new List<GfxLightGridColors> { colors[0], colors[1] };
            var indices = new Dictionary<string, ushort>(StringComparer.Ordinal)
            {
                [ColorKey(colors[0].RgbBytes, bits)] = 0,
                [ColorKey(colors[1].RgbBytes, bits)] = 1
            };
            var remap = new ushort[colors.Count];
            remap[1] = 1;
            for (int oldIndex = 2; oldIndex < colors.Count; oldIndex++)
            {
                string key = ColorKey(colors[oldIndex].RgbBytes, bits);
                if (!indices.TryGetValue(key, out ushort newIndex))
                {
                    newIndex = checked((ushort)reduced.Count);
                    reduced.Add(colors[oldIndex]);
                    indices.Add(key, newIndex);
                    if (reduced.Count > targetCount) break;
                }
                remap[oldIndex] = newIndex;
            }
            if (reduced.Count > targetCount) continue;
            for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
            {
                GfxLightGridEntry entry = entries[entryIndex];
                entries[entryIndex] = entry with { ColorsIndex = remap[entry.ColorsIndex] };
            }
            return (reduced, indices, bits);
        }
        throw new InvalidDataException("The light-grid palette could not be reduced to its native index range.");
    }

    private static string ColorKey(IReadOnlyList<byte> rgb, int discardedBits)
    {
        Span<byte> keyedRgb = stackalloc byte[GfxLightGridColors.SerializedSize];
        for (int index = 0; index < keyedRgb.Length; index++)
            keyedRgb[index] = (byte)(rgb[index] >> discardedBits);
        return Convert.ToHexString(keyedRgb);
    }

    private static byte[] SelectPrimaryOwners(BrushLightingScene scene, ushort[] mins, ushort[] maxs,
        int entryCount, out BitArray solidBits)
    {
        int rows = maxs[0] - mins[0] + 1;
        int columns = maxs[1] - mins[1] + 1;
        int depth = maxs[2] - mins[2] + 1;
        var owners = new byte[entryCount];
        solidBits = new BitArray(entryCount);
        for (int x = 0; x < rows; x++)
        for (int y = 0; y < columns; y++)
        for (int z = 0; z < depth; z++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            Vector3 point = GridPoint(mins[0] + x, mins[1] + y, mins[2] + z);
            int index = (x * columns + y) * depth + z;
            if (scene.IsInsideSolid(point))
                solidBits[index] = true;
            else
                owners[index] = scene.PrimaryLightAt(point);
        }

        // PS3 blends grid RGB, but ordinary Sun and local primary indices compete
        // for one runtime light. Separate them by a layer of fully baked None rows.
        // All eight corners of an interpolation cell are within one step per axis.
        // Baking these rows with owner 0 below includes Sun; changing only the
        // serialized index would lose its direct contribution.
        for (int x = 0; x < rows; x++)
        for (int y = 0; y < columns; y++)
        for (int z = 0; z < depth; z++)
        {
            scene.CancellationToken.ThrowIfCancellationRequested();
            int index = (x * columns + y) * depth + z;
            if (owners[index] > 0 && owners[index] <= scene.SunCount && HasLocalNeighbor(x, y, z))
                owners[index] = 0;
        }
        return owners;

        bool HasLocalNeighbor(int x, int y, int z)
        {
            for (int nx = Math.Max(0, x - 1); nx <= Math.Min(rows - 1, x + 1); nx++)
            for (int ny = Math.Max(0, y - 1); ny <= Math.Min(columns - 1, y + 1); ny++)
            for (int nz = Math.Max(0, z - 1); nz <= Math.Min(depth - 1, z + 1); nz++)
                if (owners[(nx * columns + ny) * depth + nz] > scene.SunCount)
                    return true;
            return false;
        }
    }

    private static Vector3 GridPoint(int x, int y, int z) => new(
        GfxLightGridCodec.CoordinateOrigin + x * GfxLightGridCodec.HorizontalSpacing,
        GfxLightGridCodec.CoordinateOrigin + y * GfxLightGridCodec.HorizontalSpacing,
        GfxLightGridCodec.CoordinateOrigin + z * GfxLightGridCodec.VerticalSpacing);

    private static GfxLightGrid CreateFallbackLightGrid(GfxLightGridColors centerColor, uint sunPrimaryLightIndex)
    {
        // Oversized maps use the canonical zero-entry/no-bake grid. Native model/static lighting
        // then falls back to the scene-center/default colors while surface lightmaps stay baked.
        return new GfxLightGrid
        {
            SunPrimaryLightIndex = sunPrimaryLightIndex,
            Mins = [0, 0, 0],
            Maxs = [0, 0, 0],
            RowAxis = GfxLightGridHorizontalAxis.X,
            ColAxis = GfxLightGridHorizontalAxis.Y,
            RowDataStart = [ushort.MaxValue],
            RawRowDataSize = 0,
            RawRowData = [],
            EntryCount = 0,
            Entries = [],
            ColorCount = 3,
            Colors =
            [
                new GfxLightGridColors(new byte[GfxLightGridColors.SerializedSize]),
                centerColor,
                GfxLightGridCodec.CreateDefault()
            ]
        };
    }

    private static void Encode(ReadOnlySpan<Vector3> irradiance, Span<byte> bytes)
    {
        for (int sample = 0; sample < irradiance.Length; sample++)
        for (int channel = 0; channel < 3; channel++)
        {
            float value = irradiance[sample][channel];
            if (!float.IsFinite(value) || value < 0)
                throw new NotSupportedException("Calculated model lighting exceeds the native light-grid range.");
            // Native light-probe RGB decodes as (2 * byte / 255)^2.
            // Saturate overbright sums, just as the surface lightmap encoder does.
            bytes[sample * 3 + channel] = (byte)MathF.Round(127.5f * MathF.Sqrt(MathF.Min(value, 4)));
        }
    }
}
