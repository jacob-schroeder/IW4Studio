using System.Buffers.Binary;
using System.Numerics;
using IW4.Game.Assets.GfxMap;

namespace IW4.Render.Lighting;

/// <summary>
/// Builds object-indexed static-model lighting source tiles during scene build.
/// The physical cache is populated later by the visibility-driven working set.
/// Tile contents, ground-lighting selection, light-grid RLE lookup, fixed-point
/// color blend, and 56-to-64 texel expansion match the PS3 consumer. Collision
/// NeedsTrace rejection is not applied until the editor has a compatible
/// CM_BoxSightTrace equivalent.
/// </summary>
public static class MapRenderStaticModelLightingAtlasBuilder
{
    private const float GridOrigin = -131072f;
    private const float MinimumCornerWeight = 0.001f;

    // These vector literals select squared RGB and unsquared alpha for direct
    // row 0x3A.
    private static readonly float LightProbeRgbScale =
        BitConverter.Int32BitsToSingle(unchecked((int)0x3C008081));
    private static readonly float LightProbeAlphaScale =
        BitConverter.Int32BitsToSingle(unchecked((int)0x3A808081));

    // The final 56-direction light-grid color uses these eight representative
    // RGB triplets before writing drawInst + 0x28.
    private static readonly byte[] LightProbeRepresentativeSamples =
        [0, 3, 12, 15, 40, 43, 52, 55];

    // Expands 56 RGB directions to one 4x4x4 tile.
    private static readonly sbyte[] ExpandedSourceSamples =
    [
        0, 1, 4, 5, 16, 17, 20, 0,
        2, 3, 6, 7, 18, 19, 3, 21,
        8, 9, 12, 13, 22, -1, 24, 25,
        10, 11, 14, 15, 15, 23, 26, 27,
        28, 29, 32, 40, 40, 41, 44, 45,
        30, 31, 43, 33, 42, 43, 46, 47,
        34, 52, 36, 37, 48, 49, 52, 53,
        55, 35, 38, 39, 50, 51, 54, 55
    ];

    public static MapRenderStaticModelLightingAtlas Build(GfxWorldAsset world)
    {
        ArgumentNullException.ThrowIfNull(world);
        IReadOnlyList<GfxStaticModelDrawInst> draws = world.Dpvs.SModelDrawInsts;
        IReadOnlyList<GfxStaticModelInst> instances = world.Dpvs.SModelInsts;
        if (instances.Count < draws.Count)
        {
            throw new InvalidDataException(
                "GfxWorld static draw and lighting-origin arrays do not share one object-index space.");
        }

        byte[] physicalAtlas = new byte[
            ModelLightingAtlasLayout.Width *
            ModelLightingAtlasLayout.Height *
            ModelLightingAtlasLayout.Depth * 4];
        byte[] sourceTiles = new byte[
            checked(draws.Count *
                ModelLightingAtlasLayout.TileByteCount)];
        var lightProbeAmbientRows = new Vector4[draws.Count];
        Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];
        for (int entryIndex = 0; entryIndex < draws.Count; entryIndex++)
        {
            GfxStaticModelDrawInst draw = draws[entryIndex];
            if ((draw.Flags & GfxStaticModelDrawInstFlags.GroundLighting) != 0)
            {
                WriteGroundTile(
                    sourceTiles,
                    entryIndex,
                    draw.GroundLighting);
                lightProbeAmbientRows[entryIndex] =
                    DecodeLightProbeAmbientRow(draw.GroundLighting);
                continue;
            }

            GfxStaticModelInst instance = instances[entryIndex];
            lightProbeAmbientRows[entryIndex] = SampleGridTile(
                world.LightGrid,
                new Vector3(instance.LightingOrigin.X, instance.LightingOrigin.Y, instance.LightingOrigin.Z),
                draw.PrimaryLightIndex, blended, sourceTiles, entryIndex);
        }

        return new MapRenderStaticModelLightingAtlas(
            physicalAtlas,
            sourceTiles,
            lightProbeAmbientRows,
            draws.Count);
    }

    internal static Vector4 SampleGridTile(
        GfxLightGrid grid, Vector3 origin, byte primaryLight, Span<byte> blended,
        byte[] sourceTiles, int entryIndex)
    {
        if (!TrySampleLightGrid(grid, origin, primaryLight, blended, out byte primaryWeight))
        {
            // Native extrapolation selects default color 1 when present.
            int fallback = grid.Colors.Count > 1 ? 1 : 0;
            if (grid.Colors.Count == 0 || grid.Colors[fallback].RgbBytes.Count != GfxLightGridColors.SerializedSize)
                return Vector4.Zero;

            CopyColors(grid.Colors[fallback], blended);
            primaryWeight = 0xff;
        }

        WriteExpandedTile(sourceTiles, entryIndex, blended, primaryWeight);
        return DecodeLightProbeAmbientRow(ReduceLightProbeAmbientColor(blended, primaryWeight));
    }

    /// <summary>
    /// Rounds the average of eight representative directions independently for
    /// RGB and preserves the caller-supplied primary-light weight in packed
    /// alpha.
    /// </summary>
    internal static GfxColor ReduceLightProbeAmbientColor(
        ReadOnlySpan<byte> rgb,
        byte alpha)
    {
        if (rgb.Length != GfxLightGridColors.SerializedSize)
        {
            throw new ArgumentException(
                "A light-probe ambient reduction requires exactly 56 RGB triplets.",
                nameof(rgb));
        }

        int red = 0;
        int green = 0;
        int blue = 0;
        foreach (byte sample in LightProbeRepresentativeSamples)
        {
            int offset = sample * 3;
            red += rgb[offset];
            green += rgb[offset + 1];
            blue += rgb[offset + 2];
        }

        return GfxColor.FromRgba(
            (byte)((red + 4) >> 3),
            (byte)((green + 4) >> 3),
            (byte)((blue + 4) >> 3),
            alpha);
    }

    /// <summary>
    /// Mirrors the PS3 static backend's drawInst + 0x28 expansion into direct
    /// code row 0x3A: RGB is scaled then squared; alpha remains linear.
    /// </summary>
    internal static Vector4 DecodeLightProbeAmbientRow(GfxColor color)
    {
        float red = color.Red * LightProbeRgbScale;
        float green = color.Green * LightProbeRgbScale;
        float blue = color.Blue * LightProbeRgbScale;
        return new Vector4(
            red * red,
            green * green,
            blue * blue,
            color.Alpha * LightProbeAlphaScale);
    }

    private static bool TrySampleLightGrid(
        GfxLightGrid grid,
        Vector3 sample,
        byte nonSunPrimaryLightIndex,
        Span<byte> output,
        out byte primaryWeight)
    {
        primaryWeight = 0;
        if (grid.Mins.Count < 3 || grid.Maxs.Count < 3 ||
            (grid.RowAxis, grid.ColAxis) is not
                (GfxLightGridHorizontalAxis.X, GfxLightGridHorizontalAxis.Y) and not
                (GfxLightGridHorizontalAxis.Y, GfxLightGridHorizontalAxis.X) ||
            grid.Entries.Count == 0 ||
            grid.Colors.Count == 0)
        {
            return false;
        }

        Span<int> pos = stackalloc int[3];
        pos[0] = ((int)MathF.Floor(sample.X) + 0x20000) >> 5;
        pos[1] = ((int)MathF.Floor(sample.Y) + 0x20000) >> 5;
        pos[2] = ((int)MathF.Floor(sample.Z) + 0x20000) >> 6;
        int rowAxis = checked((int)grid.RowAxis);
        int colAxis = checked((int)grid.ColAxis);
        float rowLerp = (Axis(sample, rowAxis) - GridOrigin) * (1f / 32f) - pos[rowAxis];
        float colLerp = (Axis(sample, colAxis) - GridOrigin) * (1f / 32f) - pos[colAxis];
        float zLerp = (sample.Z - GridOrigin) * (1f / 64f) - pos[2];
        Span<float> weights = stackalloc float[8];
        Span<int> entryIndices = stackalloc int[8];
        entryIndices.Fill(-1);
        SetWeights(weights, rowLerp, colLerp, zLerp);

        ReadQuad(grid, pos, entryIndices, 0);
        pos[rowAxis]++;
        ReadQuad(grid, pos, entryIndices, 4);
        pos[rowAxis]--;

        byte primaryIndex = 0;
        float bestPrimaryWeight = 0f;
        for (int corner = 0; corner < 8; corner++)
        {
            int index = entryIndices[corner];
            if ((uint)index >= (uint)grid.Entries.Count ||
                weights[corner] < MinimumCornerWeight)
            {
                entryIndices[corner] = -1;
                continue;
            }
            GfxLightGridEntry entry = grid.Entries[index];
            byte candidate = entry.PrimaryLightIndex;
            bool replace = primaryIndex == 0 ||
                (candidate != 0 &&
                 (primaryIndex == byte.MaxValue ||
                  (candidate != byte.MaxValue && weights[corner] > bestPrimaryWeight)));
            if (replace)
            {
                primaryIndex = candidate;
                bestPrimaryWeight = weights[corner];
            }
        }

        if (primaryIndex == byte.MaxValue)
            primaryIndex = checked((byte)grid.SunPrimaryLightIndex);
        else if (grid.HasLightRegions &&
                 primaryIndex != checked((byte)grid.SunPrimaryLightIndex))
            primaryIndex = nonSunPrimaryLightIndex;

        Span<ushort> colors = stackalloc ushort[8];
        Span<float> colorWeights = stackalloc float[8];
        int colorCount = 0;
        float totalWeight = 0f;
        float visibleWeight = 0f;
        float occludedWeight = 0f;
        for (int corner = 0; corner < 8; corner++)
        {
            int index = entryIndices[corner];
            if ((uint)index >= (uint)grid.Entries.Count)
                continue;
            GfxLightGridEntry entry = grid.Entries[index];
            float weight = weights[corner];
            totalWeight += weight;
            if (entry.PrimaryLightIndex == primaryIndex)
                visibleWeight += weight;
            else if (entry.PrimaryLightIndex == 0 ||
                     (entry.PrimaryLightIndex == byte.MaxValue &&
                      primaryIndex != 0))
            {
                // Accumulate rejected or occluded entries. CM visibility
                // suppression remains unavailable to the editor.
                occludedWeight += weight;
            }
            int existing = -1;
            for (int i = 0; i < colorCount; i++)
            {
                if (colors[i] == entry.ColorsIndex)
                {
                    existing = i;
                    break;
                }
            }
            if (existing >= 0)
                colorWeights[existing] += weight;
            else if (colorCount < colors.Length)
            {
                colors[colorCount] = entry.ColorsIndex;
                colorWeights[colorCount] = weight;
                colorCount++;
            }
        }
        if (colorCount == 0 || totalWeight <= 0f)
            return false;

        primaryWeight = QuantizePrimaryLightWeight(
            primaryIndex,
            visibleWeight,
            occludedWeight);

        if (colorCount == 1)
        {
            if ((uint)colors[0] >= (uint)grid.Colors.Count)
                return false;
            CopyColors(grid.Colors[colors[0]], output);
            return true;
        }

        Span<ushort> fixedWeights = stackalloc ushort[8];
        int fixedSum = 0;
        int largest = 0;
        float normalize = 1f / totalWeight;
        for (int i = 0; i < colorCount; i++)
        {
            int fixedWeight = (int)(normalize * 256f * colorWeights[i] + 0.5f);
            fixedWeights[i] = checked((ushort)fixedWeight);
            fixedSum += fixedWeight;
            if (fixedWeights[i] > fixedWeights[largest])
                largest = i;
        }
        fixedWeights[largest] = checked((ushort)(fixedWeights[largest] + 256 - fixedSum));
        Span<int> accumulated = stackalloc int[GfxLightGridColors.SerializedSize];
        for (int i = 0; i < colorCount; i++)
        {
            if ((uint)colors[i] >= (uint)grid.Colors.Count ||
                grid.Colors[colors[i]].RgbBytes.Count != GfxLightGridColors.SerializedSize)
                return false;
            IReadOnlyList<byte> rgb = grid.Colors[colors[i]].RgbBytes;
            int weight = fixedWeights[i];
            for (int component = 0; component < accumulated.Length; component++)
                accumulated[component] += rgb[component] * weight;
        }
        for (int component = 0; component < output.Length; component++)
            output[component] = (byte)((accumulated[component] + 127) >> 8);
        return true;
    }

    internal static byte QuantizePrimaryLightWeight(
        byte selectedPrimaryLightIndex,
        float visibleWeight,
        float occludedWeight)
    {
        if (!float.IsFinite(visibleWeight) || visibleWeight < 0f)
            throw new ArgumentOutOfRangeException(nameof(visibleWeight));
        if (!float.IsFinite(occludedWeight) || occludedWeight < 0f)
            throw new ArgumentOutOfRangeException(nameof(occludedWeight));
        float factor;
        if (selectedPrimaryLightIndex == 0)
            factor = 0f;
        else if (occludedWeight == 1f && visibleWeight != 1f)
            factor = 0.5f;
        else
        {
            float denominator = occludedWeight + visibleWeight;
            factor = denominator > 0f
                ? visibleWeight / denominator
                : 0f;
        }
        return (byte)Math.Clamp(
            (int)(factor * 255f + 0.5f), 0, 255);
    }

    private static void ReadQuad(
        GfxLightGrid grid,
        ReadOnlySpan<int> pos,
        Span<int> entries,
        int outputOffset)
    {
        entries.Slice(outputOffset, 4).Fill(-1);
        int rowAxis = checked((int)grid.RowAxis);
        int colAxis = checked((int)grid.ColAxis);
        int rowIndex = pos[rowAxis] - grid.Mins[rowAxis];
        if ((uint)rowIndex >= (uint)grid.RowDataStart.Count)
            return;
        ushort rowWordOffset = grid.RowDataStart[rowIndex];
        if (rowWordOffset == ushort.MaxValue)
            return;
        int rowOffset = rowWordOffset * 4;
        IReadOnlyList<byte> raw = grid.RawRowData;
        if (rowOffset < 0 || rowOffset + 12 > raw.Count)
            return;

        ushort colStart = ReadUInt16BigEndian(raw, rowOffset);
        ushort colCount = ReadUInt16BigEndian(raw, rowOffset + 2);
        ushort zStart = ReadUInt16BigEndian(raw, rowOffset + 4);
        ushort zCount = ReadUInt16BigEndian(raw, rowOffset + 6);
        uint firstEntryRaw = ReadUInt32BigEndian(raw, rowOffset + 8);
        if (firstEntryRaw > int.MaxValue)
            return;
        int firstEntry = (int)firstEntryRaw;
        int colIndex = pos[colAxis] - colStart;
        int z = pos[2] - zStart;
        if (colIndex < -1 || colIndex + 1 > colCount ||
            z < -1 || z + 1 > zCount)
            return;

        int cursor = rowOffset + 12;
        int fullRunSize = zCount > byte.MaxValue ? 4 : 3;
        if (colIndex == -1)
        {
            if (!TryReadRun(raw, cursor, zCount, out _, out int runDepth, out int baseZ))
                return;
            SetEntry(grid, entries, outputOffset + 2, firstEntry + z - baseZ,
                z - baseZ >= 0 && z - baseZ < runDepth);
            SetEntry(grid, entries, outputOffset + 3, firstEntry + z - baseZ + 1,
                z - baseZ + 1 >= 0 && z - baseZ + 1 < runDepth);
            return;
        }

        while (cursor + 2 <= raw.Count)
        {
            int runColumns = raw[cursor];
            int runDepth = raw[cursor + 1];
            if (runColumns == 0)
                return;
            if (colIndex < runColumns)
                break;
            colIndex -= runColumns;
            firstEntry += runDepth * runColumns;
            cursor += runDepth != 0 ? fullRunSize : 2;
        }
        if (cursor + 2 > raw.Count)
            return;

        int currentColumns = raw[cursor];
        int currentDepth = raw[cursor + 1];
        if (currentDepth != 0)
        {
            if (!TryReadRun(raw, cursor, zCount, out _, out currentDepth, out int baseZ))
                return;
            int localZ = z - baseZ;
            int lookup = firstEntry + colIndex * currentDepth + localZ;
            SetEntry(grid, entries, outputOffset, lookup,
                localZ >= 0 && localZ < currentDepth);
            SetEntry(grid, entries, outputOffset + 1, lookup + 1,
                localZ + 1 >= 0 && localZ + 1 < currentDepth);
            if (colIndex + 1 < currentColumns)
            {
                SetEntry(grid, entries, outputOffset + 2, lookup + currentDepth,
                    localZ >= 0 && localZ < currentDepth);
                SetEntry(grid, entries, outputOffset + 3, lookup + currentDepth + 1,
                    localZ + 1 >= 0 && localZ + 1 < currentDepth);
                return;
            }
        }
        else if (colIndex + 1 < currentColumns)
        {
            return;
        }

        if (pos[colAxis] + 1 == colStart + colCount)
            return;
        int nextCursor = cursor + (currentDepth != 0 ? fullRunSize : 2);
        int nextFirstEntry = firstEntry + currentDepth * currentColumns;
        if (!TryReadRun(raw, nextCursor, zCount, out _, out int nextDepth, out int nextBaseZ) ||
            nextDepth == 0)
            return;
        int nextLocalZ = z - nextBaseZ;
        SetEntry(grid, entries, outputOffset + 2, nextFirstEntry + nextLocalZ,
            nextLocalZ >= 0 && nextLocalZ < nextDepth);
        SetEntry(grid, entries, outputOffset + 3, nextFirstEntry + nextLocalZ + 1,
            nextLocalZ + 1 >= 0 && nextLocalZ + 1 < nextDepth);
    }

    private static bool TryReadRun(
        IReadOnlyList<byte> raw,
        int offset,
        int zCount,
        out int columns,
        out int depth,
        out int baseZ)
    {
        columns = depth = baseZ = 0;
        int size = zCount > byte.MaxValue ? 4 : 3;
        if (offset < 0 || offset + size > raw.Count)
            return false;
        columns = raw[offset];
        depth = raw[offset + 1];
        baseZ = raw[offset + 2];
        if (size == 4)
            baseZ |= raw[offset + 3] << 8;
        return true;
    }

    private static void SetEntry(
        GfxLightGrid grid,
        Span<int> entries,
        int destination,
        int entryIndex,
        bool valid)
    {
        if (valid && (uint)entryIndex < (uint)grid.Entries.Count)
            entries[destination] = entryIndex;
    }

    private static void SetWeights(
        Span<float> weights,
        float row,
        float col,
        float z)
    {
        float inverseRow = 1f - row;
        float inverseCol = 1f - col;
        float inverseZ = 1f - z;
        weights[0] = inverseRow * inverseCol * inverseZ;
        weights[1] = inverseRow * inverseCol * z;
        weights[2] = inverseRow * col * inverseZ;
        weights[3] = inverseRow * col * z;
        weights[4] = row * inverseCol * inverseZ;
        weights[5] = row * inverseCol * z;
        weights[6] = row * col * inverseZ;
        weights[7] = row * col * z;
    }

    private static float Axis(Vector3 value, int axis) => axis switch
    {
        0 => value.X,
        1 => value.Y,
        2 => value.Z,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    private static void CopyColors(GfxLightGridColors colors, Span<byte> output)
    {
        if (colors.RgbBytes.Count != output.Length)
            throw new InvalidDataException("GfxLightGridColors payload is not 168 bytes.");
        for (int index = 0; index < output.Length; index++)
            output[index] = colors.RgbBytes[index];
    }

    private static void WriteGroundTile(
        byte[] sourceTiles,
        int entryIndex,
        GfxColor color)
    {
        for (int output = 0;
             output < ModelLightingAtlasLayout.TilePixelCount;
             output++)
        {
            WriteTilePixel(
                sourceTiles,
                entryIndex,
                output,
                color.Red,
                color.Green,
                color.Blue,
                color.Alpha);
        }
    }

    private static void WriteExpandedTile(
        byte[] sourceTiles,
        int entryIndex,
        ReadOnlySpan<byte> rgb,
        byte alpha)
    {
        for (int output = 0; output < ExpandedSourceSamples.Length; output++)
        {
            // Output 18 is overwritten by the final expansion mapping; output
            // 21 is intentionally never written into the cleared tile.
            if (ExpandedSourceSamples[output] < 0)
                continue;
            int source = ExpandedSourceSamples[output] * 3;
            WriteTilePixel(
                sourceTiles,
                entryIndex,
                output,
                rgb[source],
                rgb[source + 1],
                rgb[source + 2],
                alpha);
        }
    }

    private static void WriteTilePixel(
        byte[] sourceTiles,
        int entryIndex,
        int tilePixel,
        byte r,
        byte g,
        byte b,
        byte a)
    {
        int offset = checked(
            entryIndex * ModelLightingAtlasLayout.TileByteCount +
            tilePixel * 4);
        sourceTiles[offset] = r;
        sourceTiles[offset + 1] = g;
        sourceTiles[offset + 2] = b;
        sourceTiles[offset + 3] = a;
    }

    private static ushort ReadUInt16BigEndian(IReadOnlyList<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian([bytes[offset], bytes[offset + 1]]);

    private static uint ReadUInt32BigEndian(IReadOnlyList<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(
        [
            bytes[offset], bytes[offset + 1], bytes[offset + 2], bytes[offset + 3]
        ]);
}
