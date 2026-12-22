using IW4.Game.Assets;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Loaders.Pointers;
using IW4.Loaders.Database;
using IW4.Runtime.Strings;
using IW4.Runtime.Database;

namespace IW4.Loaders.Assets;

public sealed class XAssetListReader
{
    public XAssetListSnapshot Read(FastFileCursor cursor, DbLoadContext context)
    {
        int origin = cursor.Offset;
        var header = new FastFileCursor(cursor.ReadBytes(16), decodedTapeBaseOffset: origin);
        var reader = context.PointerReader;
        int strings = header.ReadInt32();
        var names = reader.ReadCellWithCaptureHandle(header, XPointerResolutionMode.Direct);
        int count = header.ReadInt32();
        var rows = reader.ReadCellWithCaptureHandle(header, XPointerResolutionMode.Direct);
        AssetData.Check("XAssetList root", header.Offset, 16);

        IReadOnlyList<XScriptStringEntry> entries;
        IReadOnlyList<XAssetListEntrySnapshot> records;
        context.Blocks.Push(XFileBlockType.LARGE);
        try
        {
            entries = InternStrings(cursor, context, names, strings);
            if (entries.Count != strings)
                throw new InvalidDataException($"XAssetList declares {strings} script string(s), but {entries.Count} were materialized.");
            context.ZoneScriptStrings.Initialize(entries);
            records = ReadRows(cursor, context, rows, count);
        }
        finally
        {
            context.Blocks.Pop();
        }
        return new(SerializedOffset: origin, ScriptStringCount: strings,
            ScriptStringsPointer: names.Pointer.AsPointer<XPointer<string>[]>(), ScriptStrings: entries,
            AssetCount: count, AssetsPointer: rows.Pointer.AsPointer<XAsset[]>(), Assets: records);
    }

    static FastFileCursor? Table<T>(FastFileCursor source, DbLoadContext db, XPointerRead field,
        int count, int stride, string kind, string target, out int start) where T : class
    {
        var reader = db.PointerReader;
        bool inline = reader.HasInlinePayload(field.Pointer);
        if (count < 0)
            throw new InvalidDataException($"Invalid negative {kind} count {count}.");
        if (!inline)
        {
            start = 0;
            reader.ValidateOffsetPointerRange<T>(field, checked(count * stride), target);
            return null;
        }
        reader.BeginInlinePayload(field, alignment: 4);
        start = source.Offset;
        var storage = db.Blocks.LoadMemory(source, checked(count * stride), out XBlockAddress address);
        return new FastFileCursor(storage, address);
    }

    static IReadOnlyList<XScriptStringEntry> InternStrings(FastFileCursor source, DbLoadContext db,
        XPointerRead field, int count)
    {
        var table = Table<XPointer<string>[]>(source, db, field, count, 4, "script string",
            "XAssetList.scriptStrings", out int first);
        if (table is null) return [];

        // Capture every cell before replacing its serialized word with an interned handle.
        var refs = new XPointerReference[count];
        for (int n = 0; n < count; ++n)
            refs[n] = db.PointerReader.ReadCell(table, XPointerResolutionMode.Direct);

        var result = new XScriptStringEntry[count];
        for (int n = 0; n < count; ++n)
        {
            var p = refs[n];
            var text = db.PointerReader.LoadXString(source, p);
            var cell = p.CellAddress ?? throw new InvalidDataException($"Script string pointer {n} has no destination cell address.");
            var id = text == null ? ScriptStringHandle.Null : db.InternZoneString(text, ScriptStringUser.XZone).Handle;
            db.Blocks.WriteInt32(cell, id.Value);
            result[n] = new(n, first + 4 * n, cell, p.AsPointer<string>(), text, id);
        }
        return result;
    }

    static IReadOnlyList<XAssetListEntrySnapshot> ReadRows(FastFileCursor source, DbLoadContext db,
        XPointerRead field, int count)
    {
        var table = Table<XAsset[]>(source, db, field, count, 8, "asset", "XAsset[]", out int first);
        if (table is null) return [];

        var result = new XAssetListEntrySnapshot[count];
        for (int n = 0; n < count; ++n)
        {
            int pos = table.Offset;
            var type = (XAssetType)table.ReadInt32();
            bool opaque = XAssetTopLevelDispatch.Classify(type) == XAssetTopLevelDispatchKind.NativeNoOp;
            var word = opaque
                ? XPointerReference.FromRaw(table.ReadInt32(), XPointerResolutionMode.AliasCell, table.AddressAt(pos + 4))
                : db.PointerReader.ReadCell(table, XPointerResolutionMode.AliasCell);
            AssetData.Check("XAsset row", table.Offset - pos, 8);
            var cell = word.CellAddress ?? throw new InvalidDataException($"XAsset row {n} pointer has no destination cell address.");
            result[n] = new(n, first + pos, cell, type, word.AsPointer<BaseAsset>(),
                opaque ? XAssetHeaderKind.Opaque : XAssetHeaderKind.Pointer);
        }
        return result;
    }
}
