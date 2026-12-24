namespace IW4.Render.Scheduling;

// DPVS views store the lowest object index in the high bit of each 32-bit word.
internal static class DpvsVisibilityBits
{
    internal static int WordCount(int count) => checked((int)(((long)count + 31) / 32));

    internal static uint Mask(int index) => 0x8000_0000u >> (index & 31);

    internal static bool IsSet(ReadOnlySpan<uint> words, int index) =>
        (words[index >> 5] & Mask(index)) != 0;

    internal static void Set(Span<uint> words, int index) => words[index >> 5] |= Mask(index);
}
