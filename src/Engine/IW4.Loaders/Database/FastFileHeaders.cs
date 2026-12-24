using IW4.Game.IO;
using IW4.Game.Database.Streaming;
using IW4.Game.Zone;
using IW4.Game.Database;
using IW4.Runtime.Database;
using System.Numerics;

namespace IW4.Loaders.Database;

public sealed record XFileLoadState(DbHeader Header, XFile XFile, ReadOnlyMemory<byte>? ZoneBytes, int XFileDataOffset);
internal readonly record struct LanguageScan(uint LanguageCount, uint SelectedLanguageIndex);

public sealed class XFileHeaderReader
{
    public XFile Read(FastFileCursor cursor)
    {
        var (total, external) = (cursor.ReadUInt32(), cursor.ReadUInt32());
        uint[] sizes = new uint[XFile.BlockCount];
        foreach (ref uint size in sizes.AsSpan())
            size = cursor.ReadUInt32();
        return new(total, external, sizes);
    }
}

public sealed class DbHeaderReader
{
    public DbHeader Read(FastFileCursor cursor, DbLoadContext context)
    {
        var origin = cursor.Offset;
        var signature = cursor.ReadFixedString(DbHeader.MagicByteLength);
        if (signature != DbHeader.UnsignedMagic)
            throw new InvalidDataException($"Expected PS3 fastfile magic '{DbHeader.UnsignedMagic}' at 0x{origin:X}, got '{signature}'.");

        var revision = (XFileVersion)cursor.ReadUInt32();
        var updatable = cursor.ReadByte() != 0;
        var timestamp = cursor.ReadUInt64();
        var languages = cursor.ReadUInt32();
        if (!DbLanguageMask.IsSupported(languages))
            throw new InvalidDataException("Fastfile language mask must contain only supported PS3 IW4 language bits.");
        var selected = context.SelectedLanguageMask;
        if (selected == 0)
            context.SelectedLanguageMask = selected = 1u << BitOperations.TrailingZeroCount(languages);
        else if (!DbLanguageMask.IsSingleLanguage(selected))
            throw new InvalidDataException("A selected language must contain exactly one supported PS3 IW4 language bit.");
        else if ((languages & selected) == 0)
            throw new InvalidDataException($"Fastfile language mask 0x{languages:X} does not contain selected language 0x{selected:X}.");

        uint count = cursor.ReadUInt32();
        if (count > DbHeader.MaximumImageStreamEntryCount)
            throw new InvalidDataException($"DB header EntryCount 0x{count:X} exceeds PS3 maximum 0x{DbHeader.MaximumImageStreamEntryCount:X}.");

        var tables = new DbHeaderImageStreamLanguageTable[BitOperations.PopCount(languages)];
        uint remaining = languages;
        for (int i = 0; i < tables.Length; ++i)
        {
            uint bit = 1u << BitOperations.TrailingZeroCount(remaining);
            remaining ^= bit;
            var rows = new DbHeaderImageStreamEntry[count];
            for (int j = 0; j < rows.Length; ++j)
            {
                int at = cursor.Offset;
                var row = rows[j] = new DbHeaderImageStreamEntry(
                    FileIndex: cursor.ReadUInt32(), SourceStart: cursor.ReadUInt32(),
                    SourceEnd: cursor.ReadUInt32(), BlockOffset: cursor.ReadUInt32(),
                    StreamOffset: cursor.ReadUInt32(), SerializedOffset: at);
                if (bit != selected) continue;
                if (row.SourceEnd > 0 && row.SourceStart > row.SourceEnd)
                    context.Diagnostics.Warn($"Image stream entry at 0x{at:X} has SourceEnd before SourceStart.");
                var low = row.StreamOffset & 65535;
                if (low != row.BlockOffset)
                    context.Diagnostics.Warn($"Image stream entry at 0x{at:X} has StreamOffset low16 0x{low:X} != BlockOffset 0x{row.BlockOffset:X}.");
            }
            tables[i] = new(i, bit, rows);
        }

        var scan = new LanguageScan((uint)tables.Length, (uint)BitOperations.PopCount(languages & (selected - 1)));
        var result = new DbHeader(
            magic: signature, version: revision, allowOnlineUpdate: updatable,
            fileCreationTimeRaw: timestamp, languageMask: languages, selectedLanguageMask: selected,
            languageCount: scan.LanguageCount, selectedLanguageIndex: scan.SelectedLanguageIndex,
            entryCount: count, languageTables: tables,
            fileSize: cursor.ReadUInt32(), maxFileSize: cursor.ReadUInt32(),
            serializedHeaderOffset: origin, serializedHeaderBytes: cursor.CopyBytes(origin, cursor.Offset - origin),
            packedStreamOffset: cursor.Offset, sourceFileLength: cursor.Length);
        context.Header = result;
        return result;
    }
}
