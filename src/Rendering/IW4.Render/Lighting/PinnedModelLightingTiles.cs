using System.Numerics;
using IW4.Game.Assets.GfxMap;
using static IW4.Render.Lighting.ModelLightingAtlasLayout;

namespace IW4.Render.Lighting;

// The preview keeps every placement resident across camera changes. Reserve the
// dynamic range first, then pin overflow and FX below it in the same atlas.
internal sealed class PinnedModelLightingTiles
{
    private readonly byte[] _tiles;

    internal int FirstEntry { get; }
    internal int Count => _tiles.Length / TileByteCount;

    internal PinnedModelLightingTiles(int count, int endExclusive)
    {
        // The recyclable static working set needs at least one entry.
        _tiles = new byte[Math.Min(count, endExclusive - 1) * TileByteCount];
        FirstEntry = Math.Min(StaticEntryCapacity, endExclusive - Count);
    }

    internal Vector4 Sample(GfxLightGrid grid, Vector3 origin, byte primaryLight,
        Span<byte> blended, int index, out Vector4 coordinates)
    {
        coordinates = EntryCoordinates(FirstEntry + index);
        return MapRenderStaticModelLightingAtlasBuilder.SampleGridTile(
            grid, origin, primaryLight, blended, _tiles, index);
    }

    internal void CopyTo(Span<byte> atlas)
    {
        for (int i = 0; i < Count; i++)
            MapRenderStaticModelLightingAtlas.CopyTileToPhysicalAtlas(
                _tiles.AsSpan(i * TileByteCount, TileByteCount), FirstEntry + i, atlas);
    }
}
