using System.Collections.Immutable;
using System.Numerics;
using IW4.Game.Database.Streaming;
using Table = IW4.Game.Database.DbHeaderImageStreamLanguageTable;

namespace IW4.Game.Database;

public sealed class DbHeaderImageStreamLanguageTable
{
    public int SerializedIndex { get; }
    public uint LanguageMask { get; }
    public ImmutableArray<DbHeaderImageStreamEntry> ImageStreamEntries { get; }

    public DbHeaderImageStreamLanguageTable(int serializedIndex, uint languageMask, IEnumerable<DbHeaderImageStreamEntry> imageStreamEntries)
    {
        SerializedIndex = serializedIndex >= 0 ? serializedIndex : throw new ArgumentOutOfRangeException(nameof(serializedIndex));
        LanguageMask = DbLanguageMask.IsSingleLanguage(languageMask) ? languageMask :
            throw new ArgumentOutOfRangeException(nameof(languageMask), "A language table must represent exactly one supported PS3 IW4 language bit.");
        ArgumentNullException.ThrowIfNull(imageStreamEntries);
        ImageStreamEntries = imageStreamEntries.ToImmutableArray();
    }
}

// A document can outlive its input cursor. Retain immutable copies of the header bytes and tables in wire order.
public sealed class DbHeader
{
    public const string UnsignedMagic = "IWffu100";
    public const int MagicByteLength = 8, UnsignedPrefixLength = 12;
    public const uint MaximumImageStreamEntryCount = 0x3800u;

    public string Magic { get; }
    public XFileVersion Version { get; }
    public bool AllowOnlineUpdate { get; }
    public ulong FileCreationTimeRaw { get; }
    public uint LanguageMask { get; }
    public uint SelectedLanguageMask { get; }
    public uint LanguageCount { get; }
    public uint SelectedLanguageIndex { get; }
    public uint EntryCount { get; }
    public ImmutableArray<Table> LanguageTables { get; }
    public string MagicType => Magic == UnsignedMagic ? "Unsigned" :
        Magic == "IWff0100" ? "Signed" : throw new ArgumentOutOfRangeException();
    // The selected language must match exactly one table. Runtime image reads share its immutable entries.
    public Table? SelectedLanguageTable { get; }
    public ImmutableArray<DbHeaderImageStreamEntry> ImageStreamEntries => SelectedLanguageTable!.ImageStreamEntries;
    public uint FileSize { get; }
    public uint MaxFileSize { get; }
    public int SerializedHeaderOffset { get; }
    public ImmutableArray<byte> SerializedHeaderBytes { get; }
    public int SerializedHeaderLength => SerializedHeaderBytes.Length;
    public int PackedStreamOffset { get; }
    public long SourceFileLength { get; }
    public DateTime FileCreationTime => DateTime.FromFileTimeUtc(checked((long)FileCreationTimeRaw));

    public DbHeader(string magic, XFileVersion version, bool allowOnlineUpdate, ulong fileCreationTimeRaw,
        uint languageMask, uint selectedLanguageMask, uint languageCount, uint selectedLanguageIndex, uint entryCount,
        IEnumerable<Table> languageTables, uint fileSize, uint maxFileSize, int serializedHeaderOffset,
        ReadOnlySpan<byte> serializedHeaderBytes, int packedStreamOffset, long sourceFileLength)
    {
        ArgumentException.ThrowIfNullOrEmpty(magic);
        ArgumentNullException.ThrowIfNull(languageTables);
        if (serializedHeaderOffset < 0) throw new ArgumentOutOfRangeException(nameof(serializedHeaderOffset));
        if (packedStreamOffset < serializedHeaderOffset) throw new ArgumentOutOfRangeException(nameof(packedStreamOffset));
        if (sourceFileLength < packedStreamOffset) throw new ArgumentOutOfRangeException(nameof(sourceFileLength));

        (Magic, Version, AllowOnlineUpdate, FileCreationTimeRaw) = (magic, version, allowOnlineUpdate, fileCreationTimeRaw);
        (LanguageMask, LanguageCount, EntryCount) = (languageMask, languageCount, entryCount);
        (SelectedLanguageIndex, SelectedLanguageMask) = (selectedLanguageIndex, selectedLanguageMask);
        LanguageTables = languageTables.ToImmutableArray();
        SelectedLanguageTable = ValidateAndSelect();
        (FileSize, MaxFileSize) = (fileSize, maxFileSize);
        (SerializedHeaderOffset, PackedStreamOffset, SourceFileLength) = (serializedHeaderOffset, packedStreamOffset, sourceFileLength);
        int expected = packedStreamOffset - serializedHeaderOffset;
        if (expected != serializedHeaderBytes.Length)
            throw new InvalidDataException($"DB header byte range has 0x{serializedHeaderBytes.Length:X} bytes, but offsets 0x{serializedHeaderOffset:X}..0x{packedStreamOffset:X} require 0x{expected:X} bytes.");
        SerializedHeaderBytes = ImmutableArray.Create<byte>(serializedHeaderBytes);
    }

    private Table ValidateAndSelect()
    {
        if (!DbLanguageMask.IsSupported(LanguageMask))
            throw new InvalidDataException("DB header language mask contains unsupported PS3 IW4 language bits.");
        if (LanguageCount != BitOperations.PopCount(LanguageMask))
            throw new InvalidDataException("DB header language count does not match its language mask.");
        if (LanguageCount != LanguageTables.Length)
            throw new InvalidDataException($"DB header declares {LanguageCount} language table(s), but captured {LanguageTables.Length}.");

        uint covered = 0;
        for (int i = 0; i < LanguageTables.Length; ++i)
        {
            var row = LanguageTables[i];
            if (i != row.SerializedIndex)
                throw new InvalidDataException($"DB header language table {i} has serialized index {row.SerializedIndex}.");
            if ((row.LanguageMask & LanguageMask) == 0)
                throw new InvalidDataException($"DB header language table {i} has mask 0x{row.LanguageMask:X} outside header mask 0x{LanguageMask:X}.");
            int count = row.ImageStreamEntries.Length;
            if (count != EntryCount)
                throw new InvalidDataException($"DB header language table {i} has {count} entry/entries, but EntryCount is {EntryCount}.");
            covered |= row.LanguageMask;
        }
        if (covered != LanguageMask)
            throw new InvalidDataException("DB header contains duplicate language-table masks.");
        if ((covered & SelectedLanguageMask) == 0 || !DbLanguageMask.IsSingleLanguage(SelectedLanguageMask))
            throw new InvalidDataException("DB header selected language must be one supported bit present in its language mask.");
        if (SelectedLanguageIndex >= LanguageCount || LanguageTables[(int)SelectedLanguageIndex].LanguageMask != SelectedLanguageMask)
            throw new InvalidDataException("DB header selected-language index does not identify its selected language table.");
        return LanguageTables[(int)SelectedLanguageIndex];
    }

    public Table GetLanguageTable(uint languageMask)
    {
        foreach (var row in LanguageTables)
            if (row.LanguageMask == languageMask) return row;
        throw new KeyNotFoundException($"DB header contains no image-stream table for language mask 0x{languageMask:X}.");
    }
}
