using System.Buffers;
using System.IO.Compression;
using IW4.Loaders.Compression;
using IW4.Loaders.IO;
using static IW4.Loaders.Database.DbPackedStreamReader;

namespace IW4.Loaders.Database;

// A frame can be shorter than 64 KiB anywhere in the stream. Keep the actual decoded
// boundaries and the same open file, so replacing a path cannot redirect a live asset.
internal sealed class DependencyPayloadSource(SysFileHandle file) : IDisposable
{
    private readonly List<(int Start, int Length, int FileOffset, int PackedLength, uint Checksum)> frames = [];
    private readonly Lock gate = new();
    private byte[]? page;
    private int current = -1;

    // Several small leaves can reference the same frame far apart in the load.
    // Keep at most 8 MiB of paired packed/decoded pages only during registration.
    private (int Index, int Length, byte[]? Buffer)[]? recent = new (int, int, byte[]?)[64];

    internal bool HasPayloads { get; private set; }

    internal ReadOnlyMemory<byte> Payload(int offset, int length)
    {
        HasPayloads = true;
        return new DependencyPayload(this, offset, length).Memory;
    }

    internal void Index(int start, int length, int fileOffset, int packedLength, uint checksum)
    {
        if (length > 0) frames.Add((start, length, fileOffset, packedLength, checksum));
    }

    internal byte[] Read(int offset, int length)
    {
        lock (gate)
        {
            _ = file.Handle; // Reject reads after disposal even on a cached page.
            int low = 0, high = frames.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (frames[mid].Start <= offset) low = mid + 1;
                else high = mid;
            }

            var result = new byte[length];
            int written = 0;
            using var decoder = new DeflateDecoder();
            for (int index = low - 1; written < length; index++)
            {
                var frame = frames[index];
                int start = offset + written - frame.Start;
                int count = Math.Min(frame.Length - start, length - written);
                ReadPage(index, decoder).Slice(start, count).CopyTo(result.AsSpan(written));
                written += count;
            }
            return result;
        }
    }

    private ReadOnlySpan<byte> ReadPage(int index, DeflateDecoder decoder)
    {
        if (index == current) return page;
        current = -1;
        page ??= new byte[FullBlockSize];
        var frame = frames[index];
        if (frame.PackedLength == FullBlockSize)
        {
            file.ReadExactlyAt(frame.FileOffset, page);
            Validate(index, page.Length, Deflate.Checksum(page));
        }
        else
        {
            byte[] packed = ArrayPool<byte>.Shared.Rent(frame.PackedLength);
            try
            {
                var bytes = packed.AsSpan(0, frame.PackedLength);
                file.ReadExactlyAt(frame.FileOffset, bytes);
                DecodePage(index, bytes, page, decoder);
            }
            finally { ArrayPool<byte>.Shared.Return(packed); }
        }
        current = index;
        return page;
    }

    private void DecodePage(int index, ReadOnlySpan<byte> bytes, Span<byte> destination, DeflateDecoder decoder)
    {
        // Always compare the newly read bytes, including the trailer. A file can
        // change in place while its original handle is still open.
        var cached = recent?[index % recent.Length];
        if (cached is { Buffer: { } buffer } hit && hit.Index == index &&
            bytes.SequenceEqual(buffer.AsSpan(0, bytes.Length)))
        {
            var decoded = buffer.AsSpan(FullBlockSize, hit.Length);
            Validate(index, decoded.Length, Deflate.Checksum(decoded));
            decoded.CopyTo(destination);
            return;
        }

        int length = Deflate.DecompressPs3HeaderlessZlib(bytes, destination, decoder, out _, out uint checksum);
        Validate(index, length, checksum);
        if (recent == null) return;
        var pair = cached?.Buffer ?? ArrayPool<byte>.Shared.Rent(2 * FullBlockSize);
        bytes.CopyTo(pair);
        destination[..length].CopyTo(pair.AsSpan(FullBlockSize));
        recent[index % recent.Length] = (index, length, pair);
    }

    private void Validate(int index, int length, uint checksum)
    {
        var frame = frames[index];
        if (length != frame.Length || checksum != frame.Checksum)
            throw new InvalidDataException($"Dependency frame at 0x{frame.FileOffset:X} changed after loading.");
    }

    internal void EndScan()
    {
        lock (gate)
        {
            if (recent == null) return;
            foreach (var entry in recent)
                if (entry.Buffer != null) ArrayPool<byte>.Shared.Return(entry.Buffer);
            recent = null;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            file.Dispose();
            page = null;
            frames.Clear();
        }
    }
}
