using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IW4.Game.Zone;
using System.IO.Compression;
using IW4.Loaders.Compression;
using IW4.Loaders.IO;
using IW4.Runtime.Diagnostics;
using IW4.Game.IO;

namespace IW4.Loaders.Database;

public sealed class DbPackedStreamReader
{
    private const ushort ZoneBlockTerminator = 1;
    internal const int FullBlockSize = 0x10000;

    internal static FastFileCursor OpenInput(SysFileHandle file)
    {
        var stream = file.Handle;
        if (!stream.CanSeek)
        {
            // The header needs the actual file length and a second pass over its wire bytes.
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return new FastFileCursor(copy.GetBuffer().AsMemory(0, (int)copy.Length));
        }

        int origin = file.File.StartOffset;
        long length = stream.Length - origin;
        if (length < 0 || length > int.MaxValue)
            throw new InvalidDataException("SysFile length is outside the managed 2 GiB source limit.");

        var packed = new byte[Math.Min(FullBlockSize, (int)length)];
        return new FastFileCursor((int)length, ReadPacked);

        ReadOnlyMemory<byte> ReadPacked(int offset, int count)
        {
            long position = origin + (long)offset;
            if (stream.Position != position) stream.Position = position;
            // Only the serialized DB header can exceed one packed frame.
            var bytes = count > packed.Length ? new byte[count] : packed;
            stream.ReadExactly(bytes.AsSpan(0, count));
            return bytes.AsMemory(0, count);
        }
    }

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
        DbLoadContext? capture = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var output = new ArrayBufferWriter<byte>();
        bool readSizeHint = false;
        using var decoder = new DeflateDecoder();
        while (true)
        {
            int frameOffset = cursor.Offset;
            var compressed = ReadFrame(cursor, declaredFileSize, diagnostics, output.WrittenCount);
            if (compressed.IsEmpty) break;
            if (!readSizeHint && output.WrittenCount >= sizeof(uint))
            {
                readSizeHint = true;
                ReserveDecodedLength(output, cursor.Length);
            }
            int length = DecodeFrame(compressed, output.GetSpan(FullBlockSize), decoder, frameOffset,
                diagnostics, out _, out bool valid);
            // Short frames may occur anywhere. Only a verified whole page at
            // its exact decoded offset can replace a canonical output page.
            if (capture is not null && valid && length == FullBlockSize && output.WrittenCount % FullBlockSize == 0)
                capture.PackedFrames.Add(output.WrittenCount,
                    (frameOffset + sizeof(ushort), compressed.Length, SHA256.HashData(compressed)));
            output.Advance(length);
        }
        return output.FreeCapacity > FullBlockSize ? output.WrittenSpan.ToArray() : output.WrittenMemory;
    }

    // An empty span denotes the end of the packed stream. A zero length word
    // on disk denotes a full uncompressed page.
    internal static ReadOnlySpan<byte> ReadFrame(FastFileCursor cursor, uint declaredFileSize,
        LoadDiagnostics diagnostics, int decodedLength)
    {
        int availableEnd = cursor.Length;
        if (cursor.Remaining < sizeof(ushort))
        {
            if (decodedLength == 0)
                throw new InvalidDataException(
                    $"Packed stream has no complete block-size word in the available file range " +
                    $"0x{cursor.Offset:X}..0x{availableEnd:X}.");
            if (cursor.Remaining != 0)
                throw new InvalidDataException("Packed stream ends in a truncated block-size word.");
            diagnostics.Warn(
                $"Packed stream has no terminator in the available file range ending at 0x{availableEnd:X}; " +
                "continuing with all complete packed blocks.");
            return [];
        }

        int frameOffset = cursor.Offset;
        ushort blockSize = cursor.ReadUInt16();
        if (blockSize == ZoneBlockTerminator)
        {
            if ((uint)cursor.Offset != declaredFileSize)
                diagnostics.Warn(
                    $"DB header FileSize 0x{declaredFileSize:X} does not match " +
                    $"the actual packed stream end 0x{cursor.Offset:X}.");
            TryConsumeTrailingTerminatorWord(cursor);
            return [];
        }

        int compressedSize = blockSize == 0 ? FullBlockSize : blockSize;
        if (compressedSize <= cursor.Remaining) return cursor.ReadSpan(compressedSize);
        if (blockSize == 0 && decodedLength > 0 && HasPaddedTerminator(cursor.ReadMemory(cursor.Remaining)))
        {
            diagnostics.Warn(
                $"Packed block at 0x{frameOffset:X} declares a 0x{FullBlockSize:X}-byte raw page, " +
                $"but the file ends at 0x{availableEnd:X} after padding and a packed-stream terminator. " +
                "Continuing with the complete packed blocks.");
            return [];
        }
        throw new InvalidDataException(
            $"Packed block at 0x{frameOffset:X} declares 0x{compressedSize:X} " +
            $"payload byte(s) past the actual file end 0x{availableEnd:X}.");
    }

    internal static int DecodeFrame(ReadOnlySpan<byte> compressed, Span<byte> output,
        DeflateDecoder decoder, int frameOffset, LoadDiagnostics diagnostics, out uint calculatedAdler, out bool valid)
    {
        if (compressed.Length == FullBlockSize)
        {
            compressed.CopyTo(output);
            calculatedAdler = Deflate.Checksum(compressed);
            valid = true;
            return FullBlockSize;
        }

        try
        {
            int length = Deflate.DecompressPs3HeaderlessZlib(compressed, output, decoder,
                out uint storedAdler, out calculatedAdler);
            valid = calculatedAdler == storedAdler;
            if (!valid)
                diagnostics.Warn(
                    $"Compressed PS3 packed-zone frame at 0x{frameOffset:X} has an Adler-32 mismatch: " +
                    $"stored 0x{storedAdler:X8}, calculated 0x{calculatedAdler:X8}; " +
                    "continuing with inflated data.");
            return length;
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(
                $"Compressed PS3 packed-zone frame at 0x{frameOffset:X} is invalid: " +
                exception.Message,
                exception);
        }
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
