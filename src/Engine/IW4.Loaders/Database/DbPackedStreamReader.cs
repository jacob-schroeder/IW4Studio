using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IW4.Game.Zone;
using System.IO.Compression;
using IW4.Loaders.Compression;
using IW4.Runtime.Diagnostics;
using IW4.Game.IO;

namespace IW4.Loaders.Database;

public sealed class DbPackedStreamReader
{
    private const ushort ZoneBlockTerminator = 1;
    internal const int FullBlockSize = 0x10000;

    public byte[] ReadZone(
        FastFileCursor cursor,
        uint declaredFileSize,
        LoadDiagnostics diagnostics)
    {
        ReadOnlyMemory<byte> decoded = ReadZoneMemory(cursor, declaredFileSize, diagnostics);
        if (MemoryMarshal.TryGetArray(decoded, out ArraySegment<byte> segment) &&
            segment.Array is { } array && segment.Offset == 0 && segment.Count == array.Length)
            return array;

        return decoded.ToArray();
    }

    // The returned slice owns its backing array; its Length is the decoded byte count.
    internal ReadOnlyMemory<byte> ReadZoneMemory(
        FastFileCursor cursor,
        uint declaredFileSize,
        LoadDiagnostics diagnostics,
        DependencyPayloadSource? dependency = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        var output = new ArrayBufferWriter<byte>();
        bool readSizeHint = false;
        int availableEnd = cursor.Length;
        if (availableEnd < cursor.Offset + sizeof(ushort))
        {
            throw new InvalidDataException(
                $"Packed stream has no complete block-size word in the available file range " +
                $"0x{cursor.Offset:X}..0x{availableEnd:X}.");
        }

        bool sawTerminator = false;
        using var decoder = new DeflateDecoder();
        while (cursor.Offset < availableEnd)
        {
            if (cursor.Offset > availableEnd - sizeof(ushort))
                throw new InvalidDataException("Packed stream ends in a truncated block-size word.");
            int frameOffset = cursor.Offset;
            ushort blockSize = cursor.ReadUInt16();

            if (blockSize == ZoneBlockTerminator)
            {
                if ((uint)cursor.Offset != declaredFileSize)
                    diagnostics.Warn(
                        $"DB header FileSize 0x{declaredFileSize:X} does not match " +
                        $"the actual packed stream end 0x{cursor.Offset:X}.");
                sawTerminator = true;
                TryConsumeTrailingTerminatorWord(cursor);
                break;
            }

            int compressedSize = blockSize == 0 ? FullBlockSize : blockSize;
            if (compressedSize > cursor.Remaining)
            {
                if (blockSize == 0 && output.WrittenCount > 0 &&
                    HasPaddedTerminator(cursor.ReadMemory(cursor.Remaining)))
                {
                    // The zone loader still validates that the decoded blocks contain all declared assets.
                    diagnostics.Warn(
                        $"Packed block at 0x{frameOffset:X} declares a 0x{FullBlockSize:X}-byte raw page, " +
                        $"but the file ends at 0x{availableEnd:X} after padding and a packed-stream terminator. " +
                        "Continuing with the complete packed blocks.");
                    sawTerminator = true;
                    break;
                }

                throw new InvalidDataException(
                    $"Packed block at 0x{frameOffset:X} declares 0x{compressedSize:X} " +
                    $"payload byte(s) past the actual file end 0x{availableEnd:X}.");
            }
            ReadOnlyMemory<byte> compressed = cursor.ReadMemory(compressedSize);
            if (!readSizeHint && output.WrittenCount >= sizeof(uint))
            {
                readSizeHint = true;
                ReserveDecodedLength(output, availableEnd);
            }

            if (blockSize == 0)
            {
                dependency?.Index(output.WrittenCount, FullBlockSize, frameOffset + sizeof(ushort),
                    compressedSize, Deflate.Checksum(compressed.Span));
                compressed.Span.CopyTo(output.GetSpan(FullBlockSize));
                output.Advance(FullBlockSize);
                continue;
            }

            try
            {
                int decompressedSize = Deflate.DecompressPs3HeaderlessZlib(
                    compressed.Span,
                    output.GetSpan(FullBlockSize)[..FullBlockSize],
                    decoder,
                    out uint storedAdler,
                    out uint calculatedAdler);
                dependency?.Index(output.WrittenCount, decompressedSize, frameOffset + sizeof(ushort),
                    compressedSize, calculatedAdler);
                output.Advance(decompressedSize);
                if (calculatedAdler != storedAdler)
                {
                    diagnostics.Warn(
                        $"Compressed PS3 packed-zone frame at 0x{frameOffset:X} has an Adler-32 mismatch: " +
                        $"stored 0x{storedAdler:X8}, calculated 0x{calculatedAdler:X8}; " +
                        "continuing with inflated data.");
                }
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException(
                    $"Compressed PS3 packed-zone frame at 0x{frameOffset:X} is invalid: " +
                    exception.Message,
                    exception);
            }
        }

        if (!sawTerminator)
        {
            diagnostics.Warn(
                $"Packed stream has no terminator in the available file range ending at 0x{availableEnd:X}; " +
                "continuing with all complete packed blocks.");
        }
        // The dependency tape is discarded after registration. Avoid a full-size
        // trimming copy for that temporary buffer.
        return dependency == null && output.FreeCapacity > FullBlockSize
            ? output.WrittenSpan.ToArray() : output.WrittenMemory;
    }

    private static void ReserveDecodedLength(ArrayBufferWriter<byte> output, int packedLength)
    {
        uint size = BinaryPrimitives.ReadUInt32BigEndian(output.WrittenSpan);
        long meaningfulEnd = (long)size + XFile.SerializedSize;
        long paddedLength = (meaningfulEnd + FullBlockSize - 1) / FullBlockSize * FullBlockSize;
        // An unvalidated header is a capacity hint only. Larger or unusually
        // compressible zones grow normally as their actual bytes arrive.
        long maxHint = Math.Min(512L * 1024 * 1024, (long)packedLength * 8);
        if (paddedLength > output.Capacity && paddedLength <= maxHint)
            output.GetMemory((int)paddedLength - output.WrittenCount);
    }

    private static bool HasPaddedTerminator(ReadOnlyMemory<byte> tail)
    {
        // The first nonzero byte must be the low byte of a big-endian terminator word.
        int terminatorOffset = tail.Span.IndexOfAnyExcept((byte)0) - 1;
        if (terminatorOffset < 0 || terminatorOffset % sizeof(ushort) != 0)
            return false;

        var cursor = new FastFileCursor(tail[terminatorOffset..]);
        if (cursor.ReadUInt16() != ZoneBlockTerminator)
            return false;

        TryConsumeTrailingTerminatorWord(cursor);
        return cursor.ReadMemory(cursor.Remaining).Span.IndexOfAnyExcept((byte)0) < 0;
    }

    private static void TryConsumeTrailingTerminatorWord(FastFileCursor cursor)
    {
        if (cursor.Remaining < sizeof(ushort))
            return;

        if (cursor.PeekUInt16() == ZoneBlockTerminator)
            cursor.Skip(sizeof(ushort));
    }
}
