using System.Buffers;
using System.Runtime.ExceptionServices;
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
    private const int MaxBatchFrames = 16;
    private DependencyFrame[] batch = new DependencyFrame[Math.Min(Environment.ProcessorCount * 2, MaxBatchFrames)];
    private DependencyFrame[]? spareBatch;
    private Task<(int Count, bool HasMore, ExceptionDispatchInfo? Error)>? lookahead;
    private bool hasMore;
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
        if (next == count) AdvanceBatch();
        if (!batch[next++].Consume(context.Diagnostics, source, end, out decoded)) return false;
        start = end;
        end = checked(start + decoded.Length);
        StartLookahead();
        return true;
    }

    private void AdvanceBatch()
    {
        if (lookahead is { } pending)
        {
            var result = pending.GetAwaiter().GetResult();
            lookahead = null;
            result.Error?.Throw();
            var ready = spareBatch ?? throw new InvalidOperationException("Dependency lookahead has no frame batch.");
            (batch, spareBatch) = (ready, batch);
            count = result.Count;
            hasMore = result.HasMore;
        }
        else
        {
            (count, hasMore) = ReadBatch(batch, end);
        }
        next = 0;
    }

    private (int Count, bool HasMore) ReadBatch(DependencyFrame[] frames, int decodedLength)
    {
        var cursor = input ?? throw new InvalidOperationException("Dependency header has not been read.");
        // Framing distinguishes an empty stream from a missing final terminator.
        // Decode through the first nonempty page before looking ahead.
        int limit = decodedLength == 0 ? 1 : frames.Length;
        int count = 0;
        bool hasMore = true;
        while (count < limit)
        {
            var frame = frames[count++] ??= new DependencyFrame();
            if (frame.Read(cursor, declaredSize, decodedLength)) continue;
            hasMore = false;
            break;
        }
        int pages = hasMore ? count : count - 1;
        if (pages == 1) frames[0].Decode();
        else if (pages > 1) Parallel.For(0, pages, i => frames[i].Decode());
        return (count, hasMore);
    }

    private void StartLookahead()
    {
        var cursor = input ?? throw new InvalidOperationException("Dependency header has not been read.");
        // A short packed tail is cheaper to read synchronously at the next boundary.
        if (!hasMore || lookahead != null || end == 0) return;
        // For small fastfiles the second set of buffers and worker scheduling
        // cost more than the overlap. Keep parallel decoding within each batch.
        if (cursor.Length <= 2 * MaxBatchFrames * FullBlockSize || cursor.Remaining <= FullBlockSize) return;

        // The worker owns the packed cursor until the next batch is requested.
        var frames = spareBatch ??= new DependencyFrame[batch.Length];
        int decodedLength = end;
        lookahead = Task.Run(() =>
        {
            try
            {
                var result = ReadBatch(frames, decodedLength);
                return (result.Count, result.HasMore, (ExceptionDispatchInfo?)null);
            }
            catch (Exception error)
            {
                // Surface unexpected read failures only after the current batch.
                return (0, false, ExceptionDispatchInfo.Capture(error));
            }
        });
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
        // The worker must finish using the cursor and pooled frames before release.
        lookahead?.GetAwaiter().GetResult();
        source.EndScan();
        foreach (var frame in batch) frame?.Dispose();
        if (spareBatch != null)
            foreach (var frame in spareBatch) frame?.Dispose();
    }
}
