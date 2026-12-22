using System.Numerics;

namespace IW4.Game.Database
{
    // This descriptor stores the starting offset. Loader I/O owns the live handle.
    public sealed class SysFile(int startOffset)
    {
        public int StartOffset { get; } = startOffset >= 0 ? startOffset : throw new ArgumentOutOfRangeException(nameof(startOffset));
    }

    public sealed class DbFile
    {
        public const int NameCapacity = 64;
        public SysFile SysFile { get; }
        public string Name { get; }

        public DbFile(SysFile sysFile, string name)
        {
            ArgumentNullException.ThrowIfNull(sysFile);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Contains('\0')) throw new ArgumentException("DBFile names cannot contain an embedded null.", nameof(name));
            if (name.AsSpan().ContainsAnyExceptInRange((char)0, (char)255))
                throw new ArgumentException("DBFile names must be representable by the engine's single-byte name buffer.", nameof(name));
            if (name.Length >= NameCapacity)
                throw new ArgumentException($"DBFile names must fit in the {NameCapacity}-byte engine buffer.", nameof(name));
            (SysFile, Name) = (sysFile, name);
        }
    }

    public static class DbLanguageMask
    {
        public const int BitCount = 15;
        public const uint SupportedBits = 0x7fff;
        public static bool IsSupported(uint mask) => mask is > 0 and <= SupportedBits;
        public static bool IsSingleLanguage(uint mask) => mask <= SupportedBits && BitOperations.IsPow2(mask);
    }
}

namespace IW4.Game.Database.Streaming
{
    public readonly record struct DbHeaderImageStreamEntry(uint FileIndex, uint SourceStart, uint SourceEnd,
        uint BlockOffset, uint StreamOffset, int SerializedOffset)
    {
        public const int SerializedSize = 20;
        public const uint MaximumNumberedFileIndex = 20, NamedFileIndex = uint.MaxValue;
        public uint SourceSize => unchecked(SourceEnd - SourceStart);
        public uint StreamBlockBase => StreamOffset & ~0xffffu;
        public bool IsEmpty => SourceEnd is 0;

        public static bool IsValidPackageFileIndex(uint fileIndex) =>
            fileIndex == NamedFileIndex || fileIndex > 0 && fileIndex <= MaximumNumberedFileIndex;

        public static string GetPackageFileName(uint fileIndex, string fastFilePath)
        {
            if (fileIndex == NamedFileIndex)
            {
                var name = Path.GetFileNameWithoutExtension(fastFilePath);
                const string suffix = "_load";
                return (name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name) + ".pak";
            }
            return $"imagefile{fileIndex}.pak";
        }
    }
}
