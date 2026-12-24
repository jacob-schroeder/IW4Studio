namespace IW4.Game.Zone;

// Stream addresses include immutable payloads. Store only the intervening headers, patch
// cells and alignment gaps in the writable buffer. LARGE and PHYSICAL never rewind.
internal sealed class SparseZoneBlock(XZoneMemoryBlock owner)
{
    private readonly List<(int Offset, int Stored, ReadOnlyMemory<byte> Bytes)> ranges = [];
    private readonly MemoryStream metadata = new();
    private int omitted;

    internal byte[] Materialize()
    {
        var bytes = new byte[owner.DeclaredSize];
        var stored = metadata.GetBuffer().AsSpan(0, (int)metadata.Length);
        int start = 0, destination = 0;
        foreach (var range in ranges)
        {
            stored[start..range.Stored].CopyTo(bytes.AsSpan(destination));
            range.Bytes.Span.CopyTo(bytes.AsSpan(range.Offset));
            start = range.Stored;
            destination = range.Offset + range.Bytes.Length;
        }
        stored[start..].CopyTo(bytes.AsSpan(destination));
        return bytes;
    }

    internal void Defer(int offset, ReadOnlyMemory<byte> bytes)
    {
        int stored = offset - omitted;
        EnsureCapacity(stored);
        ranges.Add((offset, stored, bytes));
        omitted += bytes.Length;
    }

    internal Span<byte> Reserve(int offset, int count)
    {
        int index = Find(offset);
        if (index < ranges.Count && offset + count > ranges[index].Offset)
            return owner.Data.AsSpan(offset, count);
        int stored = StoredOffset(offset, index);
        EnsureCapacity(stored + count);
        return metadata.GetBuffer().AsSpan(stored, count);
    }

    // C strings use the contiguous tail. A read spanning multiple stores only
    // needs to assemble the requested range, not materialize the whole block.
    internal ReadOnlySpan<byte> View(int offset, int minimum, int end)
    {
        if (minimum == 0) return [];
        var first = Segment(offset, end);
        if (first.Length >= minimum) return first;
        var bytes = new byte[minimum];
        int copied = 0;
        while (!first.IsEmpty)
        {
            int take = System.Math.Min(first.Length, minimum - copied);
            first[..take].CopyTo(bytes.AsSpan(copied));
            copied += take;
            if (copied == minimum) break;
            first = Segment(offset + copied, end);
        }
        return bytes;
    }

    private ReadOnlySpan<byte> Segment(int offset, int end)
    {
        int index = Find(offset);
        if (index < ranges.Count)
        {
            var range = ranges[index];
            if (offset >= range.Offset)
                return range.Bytes.Span[(offset - range.Offset)..];
            end = range.Offset;
        }
        int stored = StoredOffset(offset, index);
        if (stored >= metadata.Length) return [];
        return metadata.GetBuffer().AsSpan(stored, System.Math.Min(end - offset, (int)metadata.Length - stored));
    }

    // First range whose end is strictly after offset. Most writes append.
    private int Find(int offset)
    {
        int low = 0, high = ranges.Count;
        if (high == 0 || offset >= ranges[^1].Offset + ranges[^1].Bytes.Length) return high;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            var range = ranges[mid];
            if (offset < range.Offset + range.Bytes.Length) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    private int StoredOffset(int offset, int index) => offset - (index == ranges.Count
        ? omitted : ranges[index].Offset - ranges[index].Stored);

    private void EnsureCapacity(int length)
    {
        if (length > metadata.Length) metadata.SetLength(length);
    }
}
