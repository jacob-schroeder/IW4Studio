using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using IW4.Game.Database;
using IW4.Loaders.Database;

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
        using var data = new MemoryStream();
        var offsets = new PackedStreamPage[PageCount(logicalLength)];
        Write(data, segments, logicalLength, terminatorCount, compressionLevel, offsets);
        return new(data.GetBuffer().AsMemory(0, checked((int)data.Length)), offsets);
    }

    internal static int PageCount(int length) => (int)((length + (long)LogicalPageSize - 1) / LogicalPageSize);

    internal static void Write(Stream data, IReadOnlyList<ReadOnlyMemory<byte>> segments, int logicalLength,
        int terminatorCount, CompressionLevel compressionLevel, PackedStreamPage[]? offsets = null,
        LoadedXZone? original = null, Stream? source = null, CancellationToken cancellationToken = default,
        FastFileFrameIndex? previousFrames = null, FastFileFrameIndex? savedFrames = null)
    {
        if (terminatorCount < 1)
            throw new ArgumentOutOfRangeException(nameof(terminatorCount));

        int total = PageCount(logicalLength);
        int workers = Environment.ProcessorCount;
        if (workers > 2) workers--;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = workers };
        int width = total < 4 || workers == 1 ? 1 : Math.Min(total, 2 * workers);
        var frames = new ReadOnlyMemory<byte>[width];
        var matches = new int[width];
        var savedSource = previousFrames != null && source is FileStream file ? file.SafeFileHandle : null;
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
        // Each worker slot owns its compressed output until the ordered write below.
        var buffers = new MemoryStream[width];
        for (int i = 0; i < width; i++) buffers[i] = new MemoryStream(LogicalPageSize);
        for (int start = 0; start < total; start += width)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = Math.Min(total - start, width);
            for (int i = 0; i < length; i++)
            {
                int offset = (start + i) * LogicalPageSize;
                frames[i] = TakePage(i, Math.Min(LogicalPageSize, logicalLength - offset));
                matches[i] = 0;
                if (source == null || original == null || previousFrames != null) continue;
                try { matches[i] = original.ReadMatchingPackedFrame(source, offset, frames[i].Span, buffers[i].GetBuffer()); }
                catch (IOException) { source = null; } // The captured zone remains sufficient for a full rewrite.
            }

            void Prepare(int i)
            {
                try
                {
                    var page = frames[i];
                    var buffer = buffers[i];
                    var decodedHash = savedFrames != null || savedSource != null ? SHA256.HashData(page.Span) : [];
                    int matched = matches[i];
                    if (savedSource != null && previousFrames != null)
                    {
                        try { matched = previousFrames.ReadMatchingFrame(savedSource, start + i, decodedHash, buffer.GetBuffer()); }
                        catch (IOException) { matched = 0; }
                    }
                    frames[i] = matched > 0 ? buffer.GetBuffer().AsMemory(0, matched) : Compress(page, compressionLevel, buffer);
                    savedFrames?.Record(start + i, frames[i].Span, decodedHash, matched > 0 ? previousFrames : null);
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
                if (offsets is not null) offsets[start + i] = new(checked((int)data.Position), 2 + size);
                // A full raw page is represented by a zero length word.
                data.WriteByte(unchecked((byte)(size >> 8)));
                data.WriteByte(unchecked((byte)size));
                savedFrames?.SetOffset(start + i, data.Position);
                data.Write(frames[i].Span);
            }
        }
        while (terminatorCount-- > 0) data.Write([0, 1]);
    }

    private static ReadOnlyMemory<byte> Compress(ReadOnlyMemory<byte> page, CompressionLevel level, MemoryStream stream)
    {
        stream.SetLength(0);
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
