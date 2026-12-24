using System.Runtime;

namespace IW4.Studio.Desktop.Lifecycle;

internal static class LoadMemoryReclaimer
{
    private const long MinimumFragmentedBytes = 64L * 1024 * 1024;
    private const long MinimumLargeObjectFragmentedBytes = 32L * 1024 * 1024;
    private const int MinimumFragmentedHeapPercent = 12;
    private const int HighMemoryLoadPercent = 80;
    private static readonly Lock ReclamationLock = new();

    internal static void ReclaimIfNeeded(bool checkLargeObjectHeap)
    {
        lock (ReclamationLock)
        {
            GCMemoryInfo memory = GC.GetGCMemoryInfo();
            bool materiallyFragmented =
                IsFragmented(memory.HeapSizeBytes, memory.FragmentedBytes, MinimumFragmentedBytes) ||
                (checkLargeObjectHeap && IsLargeObjectHeapFragmented(memory));
            bool underMemoryPressure =
                memory.HighMemoryLoadThresholdBytes > 0 &&
                memory.MemoryLoadBytes * 100 >=
                    memory.HighMemoryLoadThresholdBytes * HighMemoryLoadPercent;
            if (!materiallyFragmented && !underMemoryPressure)
                return;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    // Temporary fastfile buffers can leave substantial holes in the large object
    // heap even when the rest of the loaded workspace is densely packed.
    private static bool IsLargeObjectHeapFragmented(GCMemoryInfo memory)
    {
        GCGenerationInfo largeObjects = memory.GenerationInfo[GC.MaxGeneration + 1];
        return IsFragmented(largeObjects.SizeAfterBytes, largeObjects.FragmentationAfterBytes,
            MinimumLargeObjectFragmentedBytes);
    }

    private static bool IsFragmented(long size, long fragmented, long minimumBytes) =>
        size > 0 && fragmented >= minimumBytes && fragmented * 100 >= size * MinimumFragmentedHeapPercent;
}
