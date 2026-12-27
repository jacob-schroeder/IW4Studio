namespace IW4.Game.Zone;

/// <summary>Byte counts in the two PS3 PMem arenas.</summary>
public readonly record struct Ps3ZoneMemory(long MainBytes, long LocalBytes)
{
    // default_mp.elf 0x27A718 requests main PMem, subject to the 0x2EAFA0
    // adjustment. 0x27A79C sets the local arena size. Other systems use both.
    public const long MpMainBytes = 169L << 20;
    public const long MpAdjustedMainBytes = MpMainBytes - (2L << 20);
    public const long MpLocalBytes = 209L << 20;

    // DB_AllocXZoneMemoryInternal (0x116CE0) groups blocks by the table at
    // 0x512280 and rounds each separately using the alignments at 0x732278.
    public static bool IsLocal(XFileBlockType block) =>
        block is XFileBlockType.PHYSICAL or XFileBlockType.VIRTUAL;

    public static long AlignedBytes(uint size) => (size + 4095L) & ~4095L;

    // TEMP rewinds when a provider finishes. Charge its high-water mark and
    // page rounding to the zone, never to each individual asset.
    public static Ps3ZoneMemory MeasurePersistent(Func<XFileBlockType, int> position)
    {
        long main = 0, local = 0;
        for (int i = 0; i < XFile.BlockCount; i++)
        {
            var block = (XFileBlockType)i;
            if (block == XFileBlockType.TEMP) continue;
            if (IsLocal(block)) local += position(block);
            else main += position(block);
        }
        return new(main, local);
    }

    public static Ps3ZoneMemory Measure(XFile file)
    {
        long main = 0, local = 0;
        for (int i = 0; i < XFile.BlockCount; i++)
        {
            long bytes = AlignedBytes(file.BlockSizes[i]);
            if (IsLocal((XFileBlockType)i)) local += bytes;
            else main += bytes;
        }
        return new(main, local);
    }

    public static Ps3ZoneMemory operator +(Ps3ZoneMemory left, Ps3ZoneMemory right) =>
        new(left.MainBytes + right.MainBytes, left.LocalBytes + right.LocalBytes);

    public static Ps3ZoneMemory operator -(Ps3ZoneMemory left, Ps3ZoneMemory right) =>
        new(left.MainBytes - right.MainBytes, left.LocalBytes - right.LocalBytes);
}
