using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using IW4.Linker.Linking;
using IW4.Loaders.Database;
using Entry = IW4.Game.Database.Streaming.DbHeaderImageStreamEntry;
using Table = IW4.Game.Database.DbHeaderImageStreamLanguageTable;

namespace IW4.Linker.Packaging;

// Header values supplied by the author, apart from rebuilt tables and sizes.
public sealed record DbHeaderAuthoringMetadata(string Magic, XFileVersion Version,
    bool AllowOnlineUpdate, ulong FileCreationTimeRaw, uint MaxFileSize)
{
    public static DbHeaderAuthoringMetadata Canonical { get; } =
        new(DbHeader.UnsignedMagic, XFileVersion.ModernWarfare2, false, 0, 0);

    public bool HasSupportedMagic => IsSupportedMagic(Magic);
    public bool HasSupportedVersion => IsSupportedVersion(Version);
    public static bool IsSupportedMagic(string? magic) => magic == Canonical.Magic;
    public static bool IsSupportedVersion(XFileVersion version) => version == Canonical.Version;

    public static DbHeaderAuthoringMetadata FromHeader(DbHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return new(header.Magic, header.Version, header.AllowOnlineUpdate, header.FileCreationTimeRaw, header.MaxFileSize);
    }
}

public enum FastFileMaxFileSizePolicy { AtLeastFileSize, ExactFileSize }

public sealed record FastFilePackagingPolicy(
    FastFileMaxFileSizePolicy MaxFileSizePolicy = FastFileMaxFileSizePolicy.AtLeastFileSize,
    bool EmitDoubleTerminator = true, CompressionLevel CompressionLevel = CompressionLevel.SmallestSize)
{
    public static FastFilePackagingPolicy Canonical { get; } = new();
    public static FastFilePackagingPolicy Fast { get; } = new(CompressionLevel: CompressionLevel.Fastest);
}

public sealed record FastFilePackagingError(string Code, string Message);

public sealed class FastFilePackagingResult
{
    private readonly byte[]? data;
    private FastFilePackagingResult(byte[]? bytes, IEnumerable<FastFilePackagingError> errors)
    {
        data = bytes;
        Errors = Array.AsReadOnly(errors.ToArray());
    }
    public bool Succeeded => data != null;
    public ReadOnlyMemory<byte>? Bytes => data == null ? null : new ReadOnlyMemory<byte>(data);
    public IReadOnlyList<FastFilePackagingError> Errors { get; }
    internal static FastFilePackagingResult Success(byte[] bytes) => new(bytes, []);
    internal static FastFilePackagingResult Failure(IEnumerable<FastFilePackagingError> errors) => new(null, errors);
}

// Rebuilds a PS3 header around the decoded zone. Streamed image references
// require one complete, equal-cardinality table per selected language.
public sealed class FastFilePackager
{
    private static bool Contains(uint mask, uint bit) =>
        (mask & bit) != 0 && DbLanguageMask.IsSingleLanguage(bit);

    private static string? Invalid(Entry entry)
    {
        if (entry.IsEmpty && (entry.FileIndex | entry.SourceStart | entry.SourceEnd | entry.BlockOffset | entry.StreamOffset) != 0)
            return "An empty image-stream entry must contain five zero wire fields.";
        if (!entry.IsEmpty && entry.FileIndex == 0)
            return "A nonempty image-stream entry must reference an external imagefile with a nonzero file index.";
        if (!entry.IsEmpty && entry.SourceStart >= entry.SourceEnd)
            return "A nonempty image-stream entry requires a positive physical source range.";
        if (entry.BlockOffset != (entry.StreamOffset & ushort.MaxValue))
            return "An image-stream entry block offset must equal the low 16 bits of its stream offset.";
        return null;
    }

    private static Entry Freeze(Entry entry) => Invalid(entry) is string reason ?
        throw new InvalidDataException(reason) : entry with { SerializedOffset = -1 };

    public FastFilePackagingResult PackageGreenfield(ReadOnlyMemory<byte> decodedZone, uint languageMask,
        uint selectedLanguageMask, IEnumerable<Table>? imageStreamLanguageTables = null,
        FastFilePackagingPolicy? policy = null, DbHeaderAuthoringMetadata? headerMetadata = null)
    {
        try
        {
            var header = CreateHeader(languageMask, selectedLanguageMask, imageStreamLanguageTables, headerMetadata);
            return Package(decodedZone, header, policy);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            return FastFilePackagingResult.Failure([new("package.greenfieldHeader", ex.Message)]);
        }
    }

    private static DbHeader CreateHeader(uint languageMask, uint selectedLanguageMask,
        IEnumerable<Table>? imageStreamLanguageTables, DbHeaderAuthoringMetadata? headerMetadata)
    {
        if (!DbLanguageMask.IsSupported(languageMask))
            throw new ArgumentOutOfRangeException(nameof(languageMask),
                "A greenfield PS3 language mask must contain supported language bits.");
        if (!Contains(languageMask, selectedLanguageMask))
            throw new ArgumentOutOfRangeException(nameof(selectedLanguageMask),
                "The selected language must be one bit present in the language mask.");

        var inputs = imageStreamLanguageTables?.Select(table => table ?? throw new ArgumentException(
            "Image stream language tables cannot contain null.", "languageTablesSource")).ToArray() ?? [];
        var sources = inputs.ToDictionary(table => table.LanguageMask);
        int count = BitOperations.PopCount(languageMask);
        if (sources.Count > 0 && (sources.Count != count || sources.Keys.Any(mask => !Contains(languageMask, mask))))
            throw new InvalidDataException("Imagefile references must provide exactly one table for every zone language.");

        var tables = new List<Table>(count);
        uint left = languageMask;
        while (left != 0)
        {
            uint bit = 1u << BitOperations.TrailingZeroCount(left);
            left ^= bit;
            IEnumerable<Entry> entries = sources.TryGetValue(bit, out var table)
                ? table.ImageStreamEntries.Select(Freeze) : [];
            var next = new Table(tables.Count, bit, entries);
            int entryCount = next.ImageStreamEntries.Length;
            if (entryCount > DbHeader.MaximumImageStreamEntryCount || entryCount % GfxImageStreamData.EntryCount != 0)
                throw new InvalidDataException($"An imagefile reference table requires {GfxImageStreamData.EntryCount} entries per streamed image and at most 0x{DbHeader.MaximumImageStreamEntryCount:X} entries.");
            if (tables.Count > 0 && entryCount != tables[0].ImageStreamEntries.Length)
                throw new InvalidDataException("Every imagefile reference language table must have equal cardinality.");
            tables.Add(next);
        }
        int selected = tables.FindIndex(table => table.LanguageMask == selectedLanguageMask);
        if (selected == -1)
            throw new InvalidDataException("Selected language is absent from the rebuilt table order.");
        var metadata = headerMetadata ?? DbHeaderAuthoringMetadata.Canonical;
        return new DbHeader(metadata.Magic, metadata.Version, metadata.AllowOnlineUpdate, metadata.FileCreationTimeRaw,
            languageMask, selectedLanguageMask, checked((uint)count), checked((uint)selected),
            checked((uint)tables[0].ImageStreamEntries.Length), tables, 0, metadata.MaxFileSize, 0, [], 0, 0);
    }

    private static IEnumerable<FastFilePackagingError> Problems(DbHeader header)
    {
        if (!DbHeaderAuthoringMetadata.IsSupportedMagic(header.Magic))
            yield return new("header.magic", $"PS3 packaging requires the eight-byte magic '{DbHeader.UnsignedMagic}'.");
        if (!DbHeaderAuthoringMetadata.IsSupportedVersion(header.Version))
            yield return new("header.version", $"PS3 IW4 packaging requires version {(uint)XFileVersion.ModernWarfare2}.");
        if (!DbLanguageMask.IsSupported(header.LanguageMask))
            yield return new("header.languageMask", "Language mask must contain supported PS3 language bits.");
        var tables = header.LanguageTables;
        if (tables.Length != header.LanguageCount || tables.Length != BitOperations.PopCount(header.LanguageMask)
            || !Contains(header.LanguageMask, header.SelectedLanguageMask))
            yield return new("header.languageTables", "Language mask, selected language, count, and serialized tables disagree.");
        for (int i = 0; i < tables.Length; ++i)
        {
            var table = tables[i];
            var entries = table.ImageStreamEntries;
            if (i != table.SerializedIndex || !Contains(header.LanguageMask, table.LanguageMask) || header.EntryCount != entries.Length)
                yield return new("header.languageTables", $"Language table {i} is not representable in PS3 header order.");
            for (int j = 0; j < entries.Length; ++j)
                if (Invalid(entries[j]) is string reason)
                    yield return new("header.imageStreamEntry", $"Language table {i} entry {j}: {reason}");
        }
    }

    public FastFilePackagingResult Package(ReadOnlyMemory<byte> decodedZone, DbHeader envelope,
        FastFilePackagingPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var issues = Problems(envelope).ToArray();
        if (issues.Length > 0) return FastFilePackagingResult.Failure(issues);
        try
        {
            using var output = new MemoryStream();
            WritePackage(output, [decodedZone], envelope, policy ?? FastFilePackagingPolicy.Canonical);
            return FastFilePackagingResult.Success(output.ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            return FastFilePackagingResult.Failure([new("package.layout", ex.Message)]);
        }
    }

    public byte[] PackageLinkedZone(ZoneLinkResult link)
    {
        using var output = new MemoryStream();
        WriteLinkedZone(output, link, DbHeaderAuthoringMetadata.Canonical);
        return output.ToArray();
    }

    public FastFileFrameIndex? WriteLinkedZone(Stream destination, ZoneLinkResult link, DbHeaderAuthoringMetadata metadata,
        LoadedXZone? original = null, Stream? source = null, CancellationToken cancellationToken = default,
        FastFilePackagingPolicy? policy = null, FastFileFrameIndex? previousFrames = null, bool captureFrames = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(metadata);
        if (!link.Succeeded) throw new InvalidOperationException("Cannot package a failed zone link.");
        if (!destination.CanSeek || !destination.CanWrite || destination.Length != 0)
            throw new ArgumentException("The fastfile destination must be empty, writable and seekable.", nameof(destination));
        var header = CreateHeader(link.LanguageMask, link.SelectedLanguageMask, link.ImageStreamLanguageTables, metadata);
        if (Problems(header).FirstOrDefault() is { } error)
            throw new InvalidDataException($"{error.Code}: {error.Message}");
        var index = captureFrames ? new FastFileFrameIndex(PackedStreamEncoder.PageCount(link.DecodedLength)) : null;
        WritePackage(destination, link.Segments, header, policy ?? FastFilePackagingPolicy.Canonical,
            original, source, cancellationToken, previousFrames, index);
        return index;
    }

    // The caller verified the source and kept the same language mask, tables and zone data.
    public static void CopyWithHeader(Stream destination, Stream source, DbHeader header, DbHeaderAuthoringMetadata metadata)
    {
        if (header.SerializedHeaderOffset != 0 || header.Magic != metadata.Magic || header.Version != metadata.Version ||
            !metadata.HasSupportedMagic || !metadata.HasSupportedVersion || source.Length != header.SourceFileLength)
            throw new InvalidDataException("The saved fastfile does not match the expected PS3 header.");
        WriteHeader(destination, header, metadata, header.PackedStreamOffset, header.FileSize,
            Math.Max(header.FileSize, metadata.MaxFileSize));
        source.Position = header.PackedStreamOffset;
        source.CopyTo(destination);
    }

    private static void WritePackage(Stream destination, IReadOnlyList<ReadOnlyMemory<byte>> segments,
        DbHeader header, FastFilePackagingPolicy options, LoadedXZone? original = null, Stream? source = null,
        CancellationToken cancellationToken = default, FastFileFrameIndex? previousFrames = null,
        FastFileFrameIndex? savedFrames = null)
    {
        int boundary = checked(DbHeader.UnsignedPrefixLength + 25 +
            header.LanguageTables.Length * (int)header.EntryCount * Entry.SerializedSize);
        destination.Position = boundary;
        PackedStreamEncoder.Write(destination, segments, segments.Sum(segment => segment.Length),
            options.EmitDoubleTerminator ? 2 : 1, options.CompressionLevel,
            original: original, source: source, cancellationToken: cancellationToken,
            previousFrames: previousFrames, savedFrames: savedFrames);
        long end = destination.Position;

        // The second physical terminator is outside the declared file size.
        uint length = checked((uint)(end - (options.EmitDoubleTerminator ? 2 : 0)));
        uint limit = options.MaxFileSizePolicy switch
        {
            FastFileMaxFileSizePolicy.ExactFileSize => length,
            FastFileMaxFileSizePolicy.AtLeastFileSize => Math.Max(length, header.MaxFileSize),
            _ => throw new InvalidDataException($"Unknown FastFileMaxFileSizePolicy '{options.MaxFileSizePolicy}'.")
        };
        WriteHeader(destination, header, DbHeaderAuthoringMetadata.FromHeader(header), boundary, length, limit);
        destination.Position = end;
    }

    private static void WriteHeader(Stream destination, DbHeader header, DbHeaderAuthoringMetadata metadata,
        int boundary, uint length, uint limit)
    {
        var file = new byte[boundary];
        PackageFormat.WritePrefix(file, metadata.Magic, metadata.Version);
        int cursor = DbHeader.UnsignedPrefixLength;
        file[cursor++] = Convert.ToByte(metadata.AllowOnlineUpdate);
        BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(cursor), metadata.FileCreationTimeRaw);
        cursor += 8;
        void Word(uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(cursor), value);
            cursor += 4;
        }
        Word(header.LanguageMask);
        Word(header.EntryCount);
        foreach (var language in header.LanguageTables)
        foreach (var entry in language.ImageStreamEntries)
        {
            Word(entry.FileIndex);
            Word(entry.SourceStart);
            Word(entry.SourceEnd);
            Word(entry.BlockOffset);
            Word(entry.StreamOffset);
        }
        Word(length);
        Word(limit);
        if (cursor != boundary)
            throw new InvalidDataException("PS3 header writer produced an inconsistent byte count.");
        destination.Position = 0;
        destination.Write(file);
    }
}
