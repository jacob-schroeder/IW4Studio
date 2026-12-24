using System.Buffers;
using System.IO.Compression;
using IW4.Game.IO;
using IW4.Game.Zone;
using IW4.Loaders.IO;
using static IW4.Loaders.Database.DbPackedStreamReader;

namespace IW4.Loaders.Database;

// Metadata and skipped payloads advance the same frame index. Only the index
// and the open file are needed once the dependency has been registered.
internal sealed class DependencyScan(SysFileHandle file, DependencyPayloadSource source, DbLoadContext context)
    : IDisposable
{
    private readonly byte[] packed = new byte[FullBlockSize];
    private readonly byte[] decoded = new byte[FullBlockSize];
    private readonly DeflateDecoder decoder = new();
    private FastFileCursor? input;
    private uint declaredSize;
    private int start, end;

    internal XFileLoadState ReadHeader(DbHeaderReader headers, XFileHeaderReader layouts)
    {
        long length = file.Handle.Length - file.File.StartOffset;
        if (length > int.MaxValue)
            throw new InvalidDataException("SysFile exceeds the managed 2 GiB source limit.");
        input = new FastFileCursor((int)length, ReadPacked);
        var header = headers.Read(input, context);
        declaredSize = header.FileSize;
        var cursor = new FastFileCursor(XFile.SerializedSize, ReadDecoded, decodedTapeBaseOffset: 0);
        var layout = layouts.Read(cursor);
        return new(header, layout, null, cursor.Offset);
    }

    internal FastFileCursor OpenData(XFile layout) =>
        new(checked(XFile.SerializedSize + (int)layout.Size), ReadDecoded, decodedTapeBaseOffset: 0);

    private ReadOnlyMemory<byte> ReadPacked(int offset, int length)
    {
        var stream = file.Handle;
        long position = file.File.StartOffset + (long)offset;
        if (stream.Position != position) stream.Position = position;
        // A serialized DB header may itself be larger than one packed frame.
        var bytes = length > packed.Length ? new byte[length] : packed;
        stream.ReadExactly(bytes.AsSpan(0, length));
        return bytes.AsMemory(0, length);
    }

    private bool NextFrame()
    {
        var cursor = input ?? throw new InvalidOperationException("Dependency header has not been read.");
        int offset = cursor.Offset;
        var bytes = ReadFrame(cursor, declaredSize, context.Diagnostics, end);
        if (bytes.IsEmpty) return false;
        int count = DecodeFrame(bytes, decoded, decoder, offset, context.Diagnostics, out uint checksum);
        start = end;
        end = checked(start + count);
        source.Index(start, count, offset + sizeof(ushort), bytes.Length, checksum);
        return true;
    }

    private ReadOnlyMemory<byte> ReadDecoded(int offset, int length)
    {
        if (offset < start)
        {
            while (offset + length > end)
                if (!NextFrame()) throw Truncated(offset, length);
            return source.Read(offset, length);
        }
        while (offset >= end)
        {
            if (!NextFrame()) throw Truncated(offset, length);
        }
        var tail = decoded.AsMemory(offset - start, end - offset);
        if (length <= tail.Length) return tail;

        // Grow on actual input rather than trusting a serialized array count.
        var bytes = new ArrayBufferWriter<byte>(Math.Min(length, FullBlockSize));
        bytes.Write(tail.Span);
        while (bytes.WrittenCount < length)
        {
            if (!NextFrame()) throw Truncated(offset, length);
            int take = Math.Min(end - start, length - bytes.WrittenCount);
            bytes.Write(decoded.AsSpan(0, take));
        }
        return bytes.WrittenMemory;
    }

    private EndOfStreamException Truncated(int offset, int count) =>
        new($"Tried to read 0x{count:X} byte(s) at 0x{offset:X}, beyond decoded dependency length 0x{end:X}.");

    internal void ValidateTail(int offset)
    {
        do
        {
            if (decoded.AsSpan(offset - start, end - offset).ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"Decoded zone has non-zero unparsed tail bytes at 0x{offset:X}..0x{end:X}; an incomplete XZone cannot be registered.");
            offset = end;
        } while (NextFrame());
    }

    public void Dispose() => decoder.Dispose();
}
