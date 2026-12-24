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
            var stream = file.Handle;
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
                ReadPage(stream, index, decoder).Slice(start, count).CopyTo(result.AsSpan(written));
                written += count;
            }
            return result;
        }
    }

    private ReadOnlySpan<byte> ReadPage(Stream stream, int index, DeflateDecoder decoder)
    {
        if (index == current) return page;
        current = -1;
        page ??= new byte[FullBlockSize];
        var frame = frames[index];
        stream.Position = frame.FileOffset;
        uint checksum;
        int length;
        if (frame.PackedLength == FullBlockSize)
        {
            stream.ReadExactly(page);
            length = page.Length;
            checksum = Deflate.Checksum(page);
        }
        else
        {
            byte[] packed = ArrayPool<byte>.Shared.Rent(frame.PackedLength);
            try
            {
                var bytes = packed.AsSpan(0, frame.PackedLength);
                stream.ReadExactly(bytes);
                length = Deflate.DecompressPs3HeaderlessZlib(bytes, page, decoder, out _, out checksum);
            }
            finally { ArrayPool<byte>.Shared.Return(packed); }
        }
        if (length != frame.Length || checksum != frame.Checksum)
            throw new InvalidDataException($"Dependency frame at 0x{frame.FileOffset:X} changed after loading.");
        current = index;
        return page;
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
