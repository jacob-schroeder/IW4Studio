using System.Buffers;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using IW4.Game.IO;
using IW4.Runtime.Diagnostics;
using static IW4.Loaders.Database.DbPackedStreamReader;

namespace IW4.Loaders.Database;

// The cursor lends its buffer only until the next read. Each parallel decode owns
// both windows and delays its diagnostics until the parser reaches this frame.
internal sealed class DependencyFrame : IDisposable
{
    private readonly byte[] packed = ArrayPool<byte>.Shared.Rent(FullBlockSize);
    private readonly byte[] decoded = ArrayPool<byte>.Shared.Rent(FullBlockSize);
    private readonly DeflateDecoder decoder = new();
    private LoadDiagnostics diagnostics = new();
    private ExceptionDispatchInfo? failure;
    private int offset, packedLength, length;
    private uint checksum;

    internal bool Read(FastFileCursor cursor, uint declaredSize, int decodedLength)
    {
        offset = cursor.Offset;
        try
        {
            var bytes = ReadFrame(cursor, declaredSize, diagnostics, decodedLength);
            bytes.CopyTo(packed);
            packedLength = bytes.Length;
            return !bytes.IsEmpty;
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            failure = ExceptionDispatchInfo.Capture(error);
            return false;
        }
    }

    internal void Decode()
    {
        try
        {
            length = DecodeFrame(packed.AsSpan(0, packedLength), decoded, decoder, offset, diagnostics,
                out checksum, out _);
        }
        catch (InvalidDataException error)
        {
            failure = ExceptionDispatchInfo.Capture(error);
        }
    }

    internal bool Consume(LoadDiagnostics target, DependencyPayloadSource source, int start,
        out ReadOnlyMemory<byte> bytes)
    {
        if (diagnostics.Warnings.Count > 0)
        {
            foreach (var warning in diagnostics.Warnings) target.Warn(warning);
            diagnostics = new();
        }
        failure?.Throw();
        if (packedLength == 0)
        {
            bytes = default;
            return false;
        }
        bytes = decoded.AsMemory(0, length);
        source.Index(start, length, offset + sizeof(ushort), packedLength, checksum);
        return true;
    }

    public void Dispose()
    {
        decoder.Dispose();
        ArrayPool<byte>.Shared.Return(packed);
        ArrayPool<byte>.Shared.Return(decoded);
    }
}
