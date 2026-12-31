using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace IW4.Linker.Packaging;

// Keep fingerprints and file positions between saves, without retaining a second decoded zone.
public sealed class FastFileFrameIndex
{
    private readonly (long Offset, int Length, byte[] Decoded, byte[] Packed)[] frames;

    internal FastFileFrameIndex(int pageCount) => frames = new (long, int, byte[], byte[])[pageCount];

    internal void Record(int page, ReadOnlySpan<byte> packed, byte[] decodedHash, FastFileFrameIndex? verifiedSource) =>
        frames[page] = verifiedSource == null
            ? (0, packed.Length, decodedHash, SHA256.HashData(packed))
            : verifiedSource.frames[page];

    internal void SetOffset(int page, long offset) => frames[page].Offset = offset;

    internal int ReadMatchingFrame(SafeFileHandle source, int page, ReadOnlySpan<byte> decodedHash, Span<byte> destination)
    {
        if (page >= frames.Length) return 0;
        var frame = frames[page];
        if (!decodedHash.SequenceEqual(frame.Decoded)) return 0;
        // Positional reads let workers verify frames independently even when the path has been replaced.
        var bytes = destination[..frame.Length];
        if (RandomAccess.Read(source, bytes, frame.Offset) != frame.Length) return 0;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return digest.SequenceEqual(frame.Packed) ? frame.Length : 0;
    }
}
