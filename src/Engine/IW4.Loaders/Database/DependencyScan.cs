using System.Buffers;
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
    private readonly DependencyFrame[] batch = new DependencyFrame[Math.Min(Environment.ProcessorCount * 2, 16)];
    private ReadOnlyMemory<byte> decoded;
    private int next, count;
    private FastFileCursor? input;
    private uint declaredSize;
    private int start, end;

    internal XFileLoadState ReadHeader(DbHeaderReader headers, XFileHeaderReader layouts)
    {
        input = OpenInput(file);
        var header = headers.Read(input, context);
        declaredSize = header.FileSize;
        var cursor = new FastFileCursor(XFile.SerializedSize, ReadDecoded, decodedTapeBaseOffset: 0);
        var layout = layouts.Read(cursor);
        return new(header, layout, null, cursor.Offset);
    }

    internal FastFileCursor OpenData(XFile layout) =>
        new(checked(XFile.SerializedSize + (int)layout.Size), ReadDecoded, decodedTapeBaseOffset: 0);

    private bool NextFrame()
    {
        if (next == count) ReadBatch();
        if (!batch[next++].Consume(context.Diagnostics, source, end, out decoded)) return false;
        start = end;
        end = checked(start + decoded.Length);
        return true;
    }

    private void ReadBatch()
    {
        var cursor = input ?? throw new InvalidOperationException("Dependency header has not been read.");
        next = count = 0;
        // Framing distinguishes an empty stream from a missing final terminator.
        // Decode through the first nonempty page before looking ahead.
        int limit = end == 0 ? 1 : batch.Length;
        int pages = 0;
        while (count < limit)
        {
            var frame = batch[count++] ??= new DependencyFrame();
            if (!frame.Read(cursor, declaredSize, end)) break;
            pages++;
        }
        if (pages == 1) batch[0].Decode();
        else if (pages > 1) Parallel.For(0, pages, i => batch[i].Decode());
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
        var tail = decoded[(offset - start)..];
        if (length <= tail.Length) return tail;

        // Grow on actual input rather than trusting a serialized array count.
        var bytes = new ArrayBufferWriter<byte>(Math.Min(length, FullBlockSize));
        bytes.Write(tail.Span);
        while (bytes.WrittenCount < length)
        {
            if (!NextFrame()) throw Truncated(offset, length);
            int take = Math.Min(end - start, length - bytes.WrittenCount);
            bytes.Write(decoded.Span[..take]);
        }
        return bytes.WrittenMemory;
    }

    private EndOfStreamException Truncated(int offset, int count) =>
        new($"Tried to read 0x{count:X} byte(s) at 0x{offset:X}, beyond decoded dependency length 0x{end:X}.");

    internal void ValidateTail(int offset)
    {
        do
        {
            if (decoded.Span[(offset - start)..].ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"Decoded zone has non-zero unparsed tail bytes at 0x{offset:X}..0x{end:X}; an incomplete XZone cannot be registered.");
            offset = end;
        } while (NextFrame());
    }

    public void Dispose()
    {
        source.EndScan();
        foreach (var frame in batch) frame?.Dispose();
    }
}
