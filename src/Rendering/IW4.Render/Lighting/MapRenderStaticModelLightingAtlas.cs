using System.Numerics;
using static IW4.Render.Lighting.ModelLightingAtlasLayout;

namespace IW4.Render.Lighting;

/// <summary>
/// Host representation of the PS3 model-lighting cache. The physical image is
/// a 512x256x4 RGBA volume with 4x4x4 tile addressing. Static-model source
/// tiles remain object-indexed on the CPU and are copied into physical
/// working-set entries as runtime handles are assigned.
/// </summary>
public sealed class MapRenderStaticModelLightingAtlas
{
    public MapRenderStaticModelLightingAtlas(
        byte[] rgbaBytes,
        byte[] sourceTileRgbaBytes,
        Vector4[] lightProbeAmbientRows,
        int entryCount)
    {
        ArgumentNullException.ThrowIfNull(rgbaBytes);
        ArgumentNullException.ThrowIfNull(sourceTileRgbaBytes);
        ArgumentNullException.ThrowIfNull(lightProbeAmbientRows);
        if (rgbaBytes.Length != Width * Height * Depth * 4)
            throw new ArgumentException("Model-lighting atlas byte size is invalid.", nameof(rgbaBytes));
        if (entryCount < 0)
            throw new ArgumentOutOfRangeException(nameof(entryCount));
        if (sourceTileRgbaBytes.Length !=
            checked(entryCount * TileByteCount))
        {
            throw new ArgumentException(
                "Static-model source tiles must remain index-parallel with model-lighting entries.",
                nameof(sourceTileRgbaBytes));
        }
        if (lightProbeAmbientRows.Length != entryCount)
        {
            throw new ArgumentException(
                "Light-probe ambient rows must remain index-parallel with model-lighting entries.",
                nameof(lightProbeAmbientRows));
        }
        RgbaBytes = rgbaBytes;
        SourceTileRgbaBytes = sourceTileRgbaBytes;
        LightProbeAmbientRows = lightProbeAmbientRows;
        EntryCount = entryCount;
    }

    /// <summary>
    /// Cleared physical-cache template used to initialize each renderer's GPU
    /// texture and renderer-local mutable backing image.
    /// </summary>
    public byte[] RgbaBytes { get; }

    internal byte[] SourceTileRgbaBytes { get; }

    /// <summary>
    /// Per-static-draw direct-code row 0x3A. The native backend derives this
    /// from the same packed representative color that owns drawInst + 0x28;
    /// consequently this array shares the atlas entry/object index space.
    /// </summary>
    public Vector4[] LightProbeAmbientRows { get; }

    public int EntryCount { get; }

    internal ReadOnlySpan<byte> GetSourceTile(int objectIndex)
    {
        if ((uint)objectIndex >= (uint)EntryCount)
            throw new ArgumentOutOfRangeException(nameof(objectIndex));
        return SourceTileRgbaBytes.AsSpan(
            checked(objectIndex * TileByteCount),
            TileByteCount);
    }

    internal void CopySourceTileToPhysicalAtlas(
        int objectIndex,
        int entryIndex,
        Span<byte> physicalAtlas)
    {
        if ((uint)entryIndex >= StaticEntryCapacity)
            throw new ArgumentOutOfRangeException(nameof(entryIndex));
        if (physicalAtlas.Length != RgbaBytes.Length)
        {
            throw new ArgumentException(
                "The physical model-lighting cache byte size is invalid.",
                nameof(physicalAtlas));
        }

        CopyTileToPhysicalAtlas(GetSourceTile(objectIndex), entryIndex, physicalAtlas);
    }

    internal static void CopyTileToPhysicalAtlas(
        ReadOnlySpan<byte> source, int entryIndex, Span<byte> physicalAtlas)
    {
        if ((uint)entryIndex >= EntryCapacity)
            throw new ArgumentOutOfRangeException(nameof(entryIndex));
        int baseX =
            (entryIndex & (EntriesPerRow - 1)) * TileWidth;
        int baseY =
            (entryIndex / EntriesPerRow) * TileHeight;
        int sourceRowByteCount = TileWidth * 4;
        for (int z = 0; z < TileDepth; z++)
        {
            for (int y = 0; y < TileHeight; y++)
            {
                int sourceOffset =
                    (z * TileHeight + y) * sourceRowByteCount;
                int destinationOffset =
                    (((z * Height + baseY + y) * Width + baseX) *
                        4);
                source.Slice(sourceOffset, sourceRowByteCount)
                    .CopyTo(physicalAtlas.Slice(
                        destinationOffset,
                        sourceRowByteCount));
            }
        }
    }
}
