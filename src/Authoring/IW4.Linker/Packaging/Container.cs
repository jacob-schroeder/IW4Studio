using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using Entry = IW4.Game.Database.Streaming.DbHeaderImageStreamEntry;
using Table = IW4.Game.Database.DbHeaderImageStreamLanguageTable;

namespace IW4.Linker.Packaging;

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
    FastFileMaxFileSizePolicy MaxFileSizePolicy = FastFileMaxFileSizePolicy.AtLeastFileSize, bool EmitDoubleTerminator = true)
{
    public static FastFilePackagingPolicy Canonical { get; } = new();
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

public sealed class FastFilePackager
{
    private static bool Contains(uint mask, uint bit) =>
        (mask & bit) != 0 && DbLanguageMask.IsSingleLanguage(bit);

    private static string? Invalid(Entry e)
    {
        if (e.IsEmpty && (e.FileIndex | e.SourceStart | e.SourceEnd | e.BlockOffset | e.StreamOffset) != 0)
            return "An empty image-stream entry must contain five zero wire fields.";
        if (!e.IsEmpty && e.FileIndex == 0)
            return "A nonempty image-stream entry must reference an external imagefile with a nonzero file index.";
        if (!e.IsEmpty && e.SourceStart >= e.SourceEnd)
            return "A nonempty image-stream entry requires a positive physical source range.";
        if (e.BlockOffset != (e.StreamOffset & ushort.MaxValue))
            return "An image-stream entry block offset must equal the low 16 bits of its stream offset.";
        return null;
    }

    private static Entry Freeze(Entry e) => Invalid(e) is string reason ?
        throw new InvalidDataException(reason) : e with { SerializedOffset = -1 };

    public FastFilePackagingResult PackageGreenfield(ReadOnlyMemory<byte> decodedZone, uint languageMask,
        uint selectedLanguageMask, IEnumerable<Table>? imageStreamLanguageTables = null,
        FastFilePackagingPolicy? policy = null, DbHeaderAuthoringMetadata? headerMetadata = null)
    {
        try
        {
            if (!DbLanguageMask.IsSupported(languageMask))
                throw new ArgumentOutOfRangeException(nameof(languageMask),
                    "A greenfield PS3 language mask must contain supported language bits.");
            if (!Contains(languageMask, selectedLanguageMask))
                throw new ArgumentOutOfRangeException(nameof(selectedLanguageMask),
                    "The selected language must be one bit present in the language mask.");

            var inputs = imageStreamLanguageTables?.Select(t => t ?? throw new ArgumentException(
                "Image stream language tables cannot contain null.", "languageTablesSource")).ToArray() ?? [];
            var sources = inputs.ToDictionary(t => t.LanguageMask);
            int count = BitOperations.PopCount(languageMask);
            if (sources.Count > 0 && (sources.Count != count || sources.Keys.Any(k => !Contains(languageMask, k))))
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
                int n = next.ImageStreamEntries.Length;
                if (n > DbHeader.MaximumImageStreamEntryCount || n % GfxImageStreamData.EntryCount != 0)
                    throw new InvalidDataException($"An imagefile reference table requires {GfxImageStreamData.EntryCount} entries per streamed image and at most 0x{DbHeader.MaximumImageStreamEntryCount:X} entries.");
                if (tables.Count > 0 && n != tables[0].ImageStreamEntries.Length)
                    throw new InvalidDataException("Every imagefile reference language table must have equal cardinality.");
                tables.Add(next);
            }
            int selected = tables.FindIndex(t => t.LanguageMask == selectedLanguageMask);
            if (selected == -1)
                throw new InvalidDataException("Selected language is absent from the rebuilt table order.");
            var m = headerMetadata ?? DbHeaderAuthoringMetadata.Canonical;
            var header = new DbHeader(m.Magic, m.Version, m.AllowOnlineUpdate, m.FileCreationTimeRaw,
                languageMask, selectedLanguageMask, checked((uint)count), checked((uint)selected),
                checked((uint)tables[0].ImageStreamEntries.Length), tables, 0, m.MaxFileSize, 0, [], 0, 0);
            return Package(decodedZone, header, policy);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            return FastFilePackagingResult.Failure([new("package.greenfieldHeader", ex.Message)]);
        }
    }

    private static IEnumerable<FastFilePackagingError> Problems(DbHeader h)
    {
        if (!DbHeaderAuthoringMetadata.IsSupportedMagic(h.Magic))
            yield return new("header.magic", $"PS3 packaging requires the eight-byte magic '{DbHeader.UnsignedMagic}'.");
        if (!DbHeaderAuthoringMetadata.IsSupportedVersion(h.Version))
            yield return new("header.version", $"PS3 IW4 packaging requires version {(uint)XFileVersion.ModernWarfare2}.");
        if (!DbLanguageMask.IsSupported(h.LanguageMask))
            yield return new("header.languageMask", "Language mask must contain supported PS3 language bits.");
        var tables = h.LanguageTables;
        if (tables.Length != h.LanguageCount || tables.Length != BitOperations.PopCount(h.LanguageMask)
            || !Contains(h.LanguageMask, h.SelectedLanguageMask))
            yield return new("header.languageTables", "Language mask, selected language, count, and serialized tables disagree.");
        for (int i = 0; i < tables.Length; ++i)
        {
            var t = tables[i];
            var entries = t.ImageStreamEntries;
            if (i != t.SerializedIndex || !Contains(h.LanguageMask, t.LanguageMask) || h.EntryCount != entries.Length)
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
            var options = policy ?? FastFilePackagingPolicy.Canonical;
            int words = options.EmitDoubleTerminator ? 2 : 1;
            byte[] body = PackedStreamEncoder.Encode(decodedZone, words, CompressionLevel.SmallestSize).Bytes;
            return FastFilePackagingResult.Success(Assemble(envelope, body, options));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            return FastFilePackagingResult.Failure([new("package.layout", ex.Message)]);
        }
    }

    private static byte[] Assemble(DbHeader h, byte[] body, FastFilePackagingPolicy options)
    {
        int boundary = checked(DbHeader.UnsignedPrefixLength + 25 +
            h.LanguageTables.Length * (int)h.EntryCount * Entry.SerializedSize);
        // The second physical terminator is outside the declared file size.
        uint length = checked((uint)(boundary + body.Length - (options.EmitDoubleTerminator ? 2 : 0)));
        uint limit = options.MaxFileSizePolicy switch
        {
            FastFileMaxFileSizePolicy.ExactFileSize => length,
            FastFileMaxFileSizePolicy.AtLeastFileSize => Math.Max(length, h.MaxFileSize),
            _ => throw new InvalidDataException($"Unknown FastFileMaxFileSizePolicy '{options.MaxFileSizePolicy}'.")
        };
        var file = new byte[checked(boundary + body.Length)];
        PackageFormat.WritePrefix(file, h.Magic, h.Version);
        int cursor = DbHeader.UnsignedPrefixLength;
        file[cursor++] = Convert.ToByte(h.AllowOnlineUpdate);
        BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(cursor), h.FileCreationTimeRaw);
        cursor += 8;
        void Word(uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(cursor), value);
            cursor += 4;
        }
        Word(h.LanguageMask);
        Word(h.EntryCount);
        foreach (var language in h.LanguageTables)
        foreach (var e in language.ImageStreamEntries)
        {
            Word(e.FileIndex);
            Word(e.SourceStart);
            Word(e.SourceEnd);
            Word(e.BlockOffset);
            Word(e.StreamOffset);
        }
        Word(length);
        Word(limit);
        if (cursor != boundary)
            throw new InvalidDataException("PS3 header writer produced an inconsistent byte count.");
        body.CopyTo(file, cursor);
        return file;
    }
}
