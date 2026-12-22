using IW4.Game.Math;
using IW4.Game.Pointers;

namespace IW4.Game.Assets.GfxMap;

public sealed class GfxAabbTree
{
    public const int SerializedSize = 0x28;

    // Conservative limit for either leaf index list copied into the PS3 visibility
    // worker's fixed scratch buffer, including its DMA alignment padding.
    public const int MaxIndexCount = 16_384;

    // 0x00: Bounds use midpoint[3] followed by nonnegative halfSize[3].
    public Bounds Bounds { get; init; } = new();

    // 0x18
    public ushort ChildCount { get; init; }

    // 0x1A
    public ushort SurfaceCount { get; init; }

    // 0x1C
    public ushort StartSurfIndex { get; init; }

    // 0x1E: Number of static-model indices addressed by +0x20.
    public ushort SModelIndexCount { get; init; }

    // 0x20: Direct ushort*. A packed pointer may select a contiguous slice of
    // an earlier inline index payload without consuming source bytes.
    public XPointer<ushort[]> SModelIndexesPointer { get; init; }
    public IReadOnlyList<ushort> SModelIndexes { get; init; } = [];

    // 0x24: Relative byte offset from this row to its first child row.
    public int ChildrenOffset { get; init; }
}
