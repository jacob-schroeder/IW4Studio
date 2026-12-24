using IW4.Game.Assets.Localize;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.Menu;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Runtime.Database;

namespace IW4.Loaders.Assets.Localize
{
    // The TEMP root is copied only after both XStrings have been materialized in LARGE.
    public sealed class LocalizeLoader() : XAssetLoader<LocalizeAsset>(XAssetType.Localize, LocalizeAsset.SerializedSize, "Localize")
    {
        protected override LocalizeAsset RegisterAsset(LocalizeAsset asset,
            ProviderRegistrationOccurrence providerRegistration, DbLoadExecutionContext context) =>
            context.DB_AddXAsset(asset, providerRegistration);

        protected override LocalizeAsset ReadBody(FastFileCursor cursor, XBlockAddress rootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, rootAddress, context, stream: true);
            var value = root.Direct<string>(context);
            var key = root.Direct<string>(context);
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = rootAddress, Offset = start,
                ValuePointer = value, NamePointer = key,
                Value = context.PointerReader.LoadXString(cursor, value),
                Name = context.PointerReader.LoadXString(cursor, key)
            };
        }
    }
}

namespace IW4.Loaders.Assets.RawFile
{
    // The TEMP root precedes its name and buffer payload in LARGE.
    public sealed class RawFileLoader() : XAssetLoader<RawFileAsset>(XAssetType.RawFile, RawFileAsset.SerializedSize, "RawFile")
    {
        protected override RawFileAsset RegisterAsset(RawFileAsset asset,
            ProviderRegistrationOccurrence providerRegistration, DbLoadExecutionContext context) =>
            context.DB_AddXAsset(asset, providerRegistration);

        protected override RawFileAsset ReadBody(FastFileCursor cursor, XBlockAddress rootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, rootAddress, context, stream: true);
            var key = root.Direct<string>(context);
            int packed = root.ReadInt32(), plain = root.ReadInt32();
            var bytes = root.Direct<byte[]>(context);
            CheckRoot(root);
            int length = packed == 0 ? checked(plain + 1) : packed;
            using var data = new AssetBlock(context);
            var text = context.PointerReader.LoadXString(cursor, key);
            ReadOnlyMemory<byte>? contents = null;
            if (bytes.Raw != 0)
            {
                var cell = bytes.CellAddress ?? throw new InvalidDataException("RawFile buffer pointer has no destination cell.");
                var blocks = context.Blocks;
                blocks.WriteInt32(cell, XPointerCodec.Encode(blocks.CurrentAddress));
                contents = blocks.LoadPayload(cursor, length);
            }
            return new()
            {
                RuntimeAddress = rootAddress, Offset = start, NamePointer = key, Name = text,
                CompressedLen = packed, Len = plain, BufferPointer = bytes, BufferMemory = contents
            };
        }
    }
}

namespace IW4.Loaders.Assets.StringTable
{
    public sealed class StringTableLoader() : XAssetLoader<StringTableAsset>(XAssetType.StringTable, StringTableAsset.SerializedSize, "StringTable")
    {
        protected override StringTableAsset RegisterAsset(StringTableAsset asset,
            ProviderRegistrationOccurrence providerRegistration, DbLoadExecutionContext context) =>
            context.DB_AddXAsset(asset, providerRegistration);

        protected override StringTableAsset ReadBody(FastFileCursor cursor, XBlockAddress rootAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var root = OpenRoot(cursor, rootAddress, context, stream: true);
            var key = root.Direct<string>(context);
            int cols = root.ReadInt32(), rows = root.ReadInt32();
            var entries = root.Direct<StringTableCell[]>(context);
            CheckRoot(root);
            if (cols < 0 || rows < 0 || (long)rows * cols > 1 << 20)
                throw new InvalidDataException($"StringTable at source 0x{start:X} has invalid dimensions {cols}x{rows}; name=0x{key.Raw:X8}, cells=0x{entries.Raw:X8}.");
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = rootAddress, Offset = start, NamePointer = key,
                ColumnCount = cols, RowCount = rows, CellsPointer = entries,
                Name = context.PointerReader.LoadXString(cursor, key),
                Cells = Cells(cursor, context, entries.Untyped, checked(rows * cols))
            };
        }

        static StringTableCell[] Cells(FastFileCursor input, DbLoadExecutionContext db, XPointerReference field, int count)
        {
            if (count < 0) throw new InvalidDataException($"Invalid negative StringTable cell count {count}.");
            if (field.Raw == 0) return [];
            var blocks = db.Blocks;
            blocks.AlignCurrent(4);
            var word = field.CellAddress ?? throw new InvalidDataException("StringTable cells pointer has no destination cell.");
            var start = blocks.CurrentAddress;
            blocks.WriteInt32(word, XPointerCodec.Encode(start));
            int stride = StringTableCell.SerializedSize;
            var bytes = blocks.Load(input, checked(stride * count), out XBlockAddress actual);
            if (start != actual)
                throw new InvalidDataException($"StringTable cells pointer patched to {start}, but Load_Stream wrote the array at {actual}.");
            var table = new FastFileCursor(bytes, start);
            var result = new StringTableCell[count];
            for (int index = 0; index < count; ++index)
            {
                int pos = table.Offset;
                var pointer = table.Direct<string>(db);
                int code = table.ReadInt32();
                AssetData.Check("StringTableCell", table.Offset - pos, stride);
                result[index] = new() { Hash = code, StringPointer = pointer, String = db.PointerReader.LoadXString(input, pointer) };
            }
            return result;
        }
    }
}

namespace IW4.Loaders.Assets.Menu
{
    public sealed class MenuFileLoader() : XAssetLoader<MenuFileAsset>(XAssetType.MenuFile, MenuFileAsset.SerializedSize, "MenuFile")
    {
        protected override MenuFileAsset RegisterAsset(MenuFileAsset asset,
            ProviderRegistrationOccurrence providerRegistration, DbLoadExecutionContext context) =>
            context.DB_AddXAsset(asset, providerRegistration);

        protected override MenuFileAsset ReadBody(FastFileCursor cursor, XBlockAddress targetAddress, DbLoadExecutionContext context)
        {
            int start = cursor.Offset;
            var memory = context.Blocks.LoadMemory(cursor, SerializedSize, out XBlockAddress at);
            if (at != targetAddress)
                throw new InvalidDataException($"{AssetName} pointer patched to {targetAddress}, but root loaded at {at}.");
            var root = new FastFileCursor(memory, at);
            var key = MenuDefLoader.ReadXStringPointer(root, context);
            int count = root.ReadInt32();
            var list = MenuDefLoader.ReadCountedPointer<XPointer<MenuDefAsset>[]>(root, context,
                XPointerResolutionMode.Direct, count, "MenuFile.menus");
            CheckRoot(root);
            using var data = new AssetBlock(context);
            return new()
            {
                RuntimeAddress = targetAddress, Offset = start, NamePointer = key,
                MenusPointer = list, MenuCount = count, Name = MenuDefLoader.ReadXString(cursor, key, context),
                Menus = ReadMenuDefPointerArray(cursor, list.Untyped, count, context)
            };
        }

        internal static IReadOnlyList<MenuDefReference> ReadMenuDefPointerArray(
            FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context)
        {
            const string label = "MenuDef*[]";
            if (count < 0) throw new InvalidDataException($"Invalid negative MenuFile menu count {count}.");
            var reader = context.PointerReader;
            switch (pointer.Type)
            {
                case PointerType.Null:
                    if (count != 0) throw new InvalidDataException($"{label} has count {count}, but its pointer is null.");
                    return [];
                case PointerType.Offset:
                    reader.ValidateOffsetPointerRange<XPointer<MenuDefAsset>[]>(pointer, checked(4 * count), label);
                    return context.ResolveMaterializedDirect<MenuDefReference[]>(pointer, label);
            }
            if (!reader.HasInlinePayload(pointer))
                throw MenuDefLoader.UnsupportedDirectTablePointer(pointer, label);

            MenuDefLoader.AlignStream(cursor, context, 4);
            reader.PatchInlinePointerCell(pointer, 4);
            var memory = context.Blocks.LoadMemory(cursor, checked(4 * count), out XBlockAddress address);
            var table = new FastFileCursor(memory, address);
            var result = new MenuDefReference[count];
            context.RegisterMaterialized(address, result, label);
            for (int index = 0; index < count; ++index)
            {
                var link = reader.ReadPointer<MenuDefAsset>(table, XPointerResolutionMode.AliasCell, XPointerNullability.Required);
                var decoder = new MenuDefLoader();
                var asset = decoder.LoadFromPointer(cursor, link.Untyped, context);
                result[index] = new(index, link, asset) { SourceMenu = decoder.SourceMenu };
            }
            return result;
        }
    }
}
