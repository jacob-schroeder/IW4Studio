using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using IW4.Game.Database;

namespace IW4.Linker.Packaging;

internal static class PackageFormat
{
    public static void WritePrefix(Span<byte> destination, string magic, XFileVersion version)
    {
        const int magicLength = DbHeader.MagicByteLength;
        if (destination.Length < DbHeader.UnsignedPrefixLength)
            throw new ArgumentException("PS3 package prefix destination is too small.", nameof(destination));
        ArgumentNullException.ThrowIfNull(magic);
        if (Encoding.Latin1.GetBytes(magic, destination[..magicLength]) != magicLength)
            throw new InvalidDataException("PS3 package magic must occupy eight bytes.");
        BinaryPrimitives.WriteUInt32BigEndian(destination[magicLength..], (uint)version);
    }
}

internal readonly record struct PackedStreamPage(int EncodedOffset, int EncodedByteCount)
{
    public int EncodedEnd => checked(EncodedByteCount + EncodedOffset);
}

internal sealed class PackedStream(ReadOnlyMemory<byte> bytes, IEnumerable<PackedStreamPage> pages)
{
    public ReadOnlyMemory<byte> Bytes { get; } = bytes;
    public IReadOnlyList<PackedStreamPage> Pages { get; } =
        Array.AsReadOnly(pages?.ToArray() ?? throw new ArgumentNullException(nameof(pages)));
}

// Encodes 64 KiB logical pages. Compressed frames retain zlib's Adler-32
// trailer after removing only CMF and FLG from the zlib wrapper.
internal static class PackedStreamEncoder
{
    public const int LogicalPageSize = 65536;

    public static PackedStream Encode(IReadOnlyList<ReadOnlyMemory<byte>> segments, int logicalLength, int terminatorCount,
        CompressionLevel compressionLevel)
    {
        if (terminatorCount < 1)
            throw new ArgumentOutOfRangeException(nameof(terminatorCount));

        int total = (int)((logicalLength + (long)LogicalPageSize - 1) / LogicalPageSize);
        int workers = Environment.ProcessorCount;
        if (workers > 2) workers--;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = workers };
        int width = total < 4 || workers == 1 ? 1 : Math.Min(total, 2 * workers);
        var frames = new ReadOnlyMemory<byte>[width];
        var scratch = new byte[width][];
        int next = 0;
        ReadOnlyMemory<byte> remaining = default;

        // Most pages can reference the input directly. For a page crossing a
        // part boundary or ending in image padding, reuse one buffer per slot.
        ReadOnlyMemory<byte> TakePage(int slot, int length)
        {
            int written = 0;
            while (written < length)
            {
                while (remaining.IsEmpty && next < segments.Count) remaining = segments[next++];
                if (remaining.IsEmpty) break;
                if (written == 0 && remaining.Length >= length)
                {
                    var page = remaining[..length];
                    remaining = remaining[length..];
                    return page;
                }
                var buffer = scratch[slot] ??= new byte[LogicalPageSize];
                int count = Math.Min(length - written, remaining.Length);
                remaining.Span[..count].CopyTo(buffer.AsSpan(written));
                remaining = remaining[count..];
                written += count;
            }
            var result = scratch[slot] ??= new byte[LogicalPageSize];
            result.AsSpan(written, length - written).Clear();
            return result.AsMemory(0, length);
        }

        var failures = new ExceptionDispatchInfo?[width];
        var offsets = new PackedStreamPage[total];
        using var data = new MemoryStream();
        for (int start = 0; start < total; start += width)
        {
            int length = Math.Min(total - start, width);
            for (int i = 0; i < length; i++)
                frames[i] = TakePage(i, Math.Min(LogicalPageSize, logicalLength - (start + i) * LogicalPageSize));

            void Prepare(int i)
            {
                try
                {
                    frames[i] = Compress(frames[i], compressionLevel);
                }
                catch (Exception error)
                {
                    failures[i] = ExceptionDispatchInfo.Capture(error);
                }
            }
            if (length > 1) Parallel.For(0, length, parallel, Prepare);
            else Prepare(0);

            for (int i = 0; i < length; i++)
            {
                failures[i]?.Throw();
                int size = frames[i].Length;
                offsets[start + i] = new(checked((int)data.Position), 2 + size);
                // A full raw page is represented by a zero length word.
                data.WriteByte(unchecked((byte)(size >> 8)));
                data.WriteByte(unchecked((byte)size));
                data.Write(frames[i].Span);
            }
        }
        while (terminatorCount-- > 0) data.Write([0, 1]);
        return new(data.GetBuffer().AsMemory(0, checked((int)data.Length)), offsets);
    }

    private static ReadOnlyMemory<byte> Compress(ReadOnlyMemory<byte> page, CompressionLevel level)
    {
        using var stream = new MemoryStream();
        using (var compressor = new ZLibStream(stream, level, true))
            compressor.Write(page.Span);
        var frame = stream.GetBuffer().AsMemory(0, checked((int)stream.Length));
        if (frame.Length < 6)
            throw new InvalidDataException("The zlib encoder produced an invalid PS3 packed frame.");
        int tag = BinaryPrimitives.ReadUInt16BigEndian(frame.Span);
        if (tag % 31 != 0 || (tag & 0x8f20) != 0x0800)
            throw new InvalidDataException("The zlib encoder produced unsupported CMF/FLG for a PS3 packed frame.");
        if (frame.Length - 2 <= ushort.MaxValue) return frame[2..];
        return page.Length == LogicalPageSize ? page :
            throw new InvalidDataException("A partial decoded page cannot be represented by one PS3 packed frame.");
    }
}
