using System.IO.Compression;
using System.Buffers;
using System.Buffers.Binary;

namespace IW4.Loaders.Compression;

internal static class Deflate
{
    static readonly bool Strict = AppContext.TryGetSwitch("System.IO.Compression.UseStrictValidation", out var enabled) && enabled;

    // Packed PS3 frames replace the two-byte zlib header with an outer big-endian size word. The
    // Adler-32 trailer remains inside the declared frame.
    public static int DecompressPs3HeaderlessZlib(ReadOnlySpan<byte> data, Span<byte> destination,
        DeflateDecoder decoder, out uint storedAdler, out uint calculatedAdler)
    {
        const int limit = 65536;
        if (data.Length < 5)
            throw new InvalidDataException("A compressed PS3 packed-zone frame must contain raw Deflate bytes plus a four-byte Adler-32 trailer.");
        if (destination.Length < limit)
            throw new ArgumentException("The PS3 packed-zone output buffer must contain at least 0x10000 bytes.", nameof(destination));

        storedAdler = BinaryPrimitives.ReadUInt32BigEndian(data[^4..]);
        data = data[..^4];
        decoder.Reset();
        int total = 0;
        Span<byte> probe = stackalloc byte[1];
        for (;;)
        {
            var status = decoder.Decompress(data, total < limit ? destination[total..limit] : probe, out int used, out int count);
            data = data[used..];
            total += count;
            if (total > limit)
                throw new InvalidDataException("A PS3 packed-zone frame inflated beyond 0x10000 bytes; the native output window is 0x10000.");
            switch (status)
            {
                case OperationStatus.InvalidData:
                    throw new InvalidDataException("The compressed PS3 packed-zone frame contains invalid Deflate data.");
                case OperationStatus.NeedMoreData when data.IsEmpty:
                    if (Strict) throw new InvalidDataException("The compressed PS3 packed-zone frame is truncated.");
                    goto case OperationStatus.Done;
                case OperationStatus.Done:
                    calculatedAdler = Checksum(destination[..total]);
                    return total;
                default:
                    if ((used | count) == 0)
                        throw new InvalidDataException("The compressed PS3 packed-zone frame made no decoding progress.");
                    break;
            }
        }
    }

    internal static uint Checksum(ReadOnlySpan<byte> frame)
    {
        // zlib's NMAX bound keeps both Adler accumulators within 32 bits between reductions.
        uint sum = 1, cumulative = 0;
        for (int start = 0; start < frame.Length; start += 5552)
        {
            foreach (var octet in frame[start..Math.Min(frame.Length, start + 5552)])
            {
                sum += octet;
                cumulative += sum;
            }
            sum %= 65521;
            cumulative %= 65521;
        }
        return sum | cumulative << 16;
    }
}
