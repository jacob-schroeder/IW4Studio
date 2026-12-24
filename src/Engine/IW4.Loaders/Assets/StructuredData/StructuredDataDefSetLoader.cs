using IW4.Loaders.Database;
using IW4.Game.Assets.StructuredData;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Runtime.Database;
using IW4.Game.IO;

namespace IW4.Loaders.Assets.StructuredData;

public sealed class StructuredDataDefSetLoader : XAssetLoader<StructuredDataDefSetAsset>
{
    public StructuredDataDefSetLoader() : base(XAssetType.StructuredDataDef, StructuredDataDefSetAsset.SerializedSize, "StructuredDataDefSet")
    {
    }

    protected override StructuredDataDefSetAsset RegisterAsset(
        StructuredDataDefSetAsset asset,
        ProviderRegistrationOccurrence providerRegistration,
        DbLoadExecutionContext context)
    {
        return context.DB_AddXAsset(asset, providerRegistration);
    }

    protected override StructuredDataDefSetAsset ReadBody(
        FastFileCursor cursor,
        XBlockAddress rootAddress,
        DbLoadExecutionContext context)
    {
        int offset = cursor.Offset;
        byte[] rootBytes = context.Blocks.Load(cursor, StructuredDataDefSetAsset.SerializedSize, out XBlockAddress loadedAddress);
        if (loadedAddress != rootAddress)
        {
            throw new InvalidDataException(
                $"StructuredDataDefSet pointer patched to {rootAddress}, but Load_Stream wrote its root at {loadedAddress}.");
        }
        var rootCursor = new FastFileCursor(rootBytes, rootAddress);

        XPointer<string> namePointer = ReadXStringPointer(rootCursor, context);
        int defCount = rootCursor.ReadInt32();
        XPointer<StructuredDataDef[]> defsPointer = ReadPointer<StructuredDataDef[]>(rootCursor, context);

        if (rootCursor.Offset != StructuredDataDefSetAsset.SerializedSize)
            throw new InvalidDataException($"StructuredDataDefSet consumed 0x{rootCursor.Offset:X} bytes instead of 0x{StructuredDataDefSetAsset.SerializedSize:X}.");


        string? name;
        IReadOnlyList<StructuredDataDef> defs;
        context.Blocks.Push(XFileBlockType.LARGE);
        try
        {
            name = context.PointerReader.LoadXString(cursor, namePointer);
            defs = ReadDefArray(cursor, defsPointer.Untyped, defCount, context);
        }
        finally
        {
            context.Blocks.Pop();
        }

        return new StructuredDataDefSetAsset
        {
            Offset = offset,
            RuntimeAddress = rootAddress,
            NamePointer = namePointer,
            Name = name,
            DefCount = defCount,
            DefsPointer = defsPointer,
            Defs = defs
        };
    }

    private static T[] ReadRows<T>(
        FastFileCursor cursor,
        XPointerReference pointer,
        int count,
        int stride,
        DbLoadExecutionContext context,
        Func<FastFileCursor, DbLoadExecutionContext, T> readRow,
        Func<T, FastFileCursor, DbLoadExecutionContext, T>? loadChildren = null)
    {
        if (count < 0)
            throw new InvalidDataException($"Invalid negative {typeof(T).Name} count {count}.");

        string label = typeof(T[]).Name;
        if (pointer.Type == PointerType.Null)
        {
            if (count == 0) return [];
            throw new InvalidDataException($"{label} has count {count}, but its pointer is null.");
        }
        if (!context.PointerReader.HasInlinePayload(pointer))
        {
            context.PointerReader.ValidateOffsetPointerRange<T[]>(pointer, checked(count * stride), label);
            return context.ResolveMaterializedDirect<T[]>(pointer, label);
        }

        AlignStream(cursor, context, 4);
        context.PointerReader.PatchInlinePointerCell(pointer, alignment: 4);
        byte[] bytes = context.Blocks.Load(cursor, checked(count * stride), out XBlockAddress tableAddress);
        var rowCursor = new FastFileCursor(bytes, tableAddress);
        var rows = new T[count];
        context.RegisterMaterialized(tableAddress, rows, label);
        for (int i = 0; i < rows.Length; i++)
        {
            int start = rowCursor.Offset;
            rows[i] = readRow(rowCursor, context);
            int consumed = rowCursor.Offset - start;
            if (consumed != stride)
                throw new InvalidDataException($"{typeof(T).Name} consumed 0x{consumed:X} bytes instead of 0x{stride:X}.");
        }

        // Inline children follow the complete table. Offset references reuse it without reading again.
        if (loadChildren is not null)
        {
            for (int i = 0; i < rows.Length; i++)
                rows[i] = loadChildren(rows[i], cursor, context);
        }

        return rows;
    }

    private static IReadOnlyList<StructuredDataDef> ReadDefArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataDef.SerializedSize, context,
            static (row, context) => new StructuredDataDef
            {
                Version = row.ReadInt32(),
                FormatChecksum = row.ReadUInt32(),
                EnumCount = row.ReadInt32(),
                EnumsPointer = ReadPointer<StructuredDataEnum[]>(row, context),
                StructCount = row.ReadInt32(),
                StructsPointer = ReadPointer<StructuredDataStruct[]>(row, context),
                IndexedArrayCount = row.ReadInt32(),
                IndexedArraysPointer = ReadPointer<StructuredDataIndexedArray[]>(row, context),
                EnumedArrayCount = row.ReadInt32(),
                EnumedArraysPointer = ReadPointer<StructuredDataEnumedArray[]>(row, context),
                RootType = ReadStructuredDataType(row),
                Size = row.ReadUInt32()
            },
            static (value, cursor, context) =>
            {
                value.Enums = ReadEnumArray(cursor, value.EnumsPointer.Untyped, value.EnumCount, context);
                value.Structs = ReadStructArray(cursor, value.StructsPointer.Untyped, value.StructCount, context);
                value.IndexedArrays = ReadIndexedArray(cursor, value.IndexedArraysPointer.Untyped, value.IndexedArrayCount, context);
                value.EnumedArrays = ReadEnumedArray(cursor, value.EnumedArraysPointer.Untyped, value.EnumedArrayCount, context);
                return value;
            });

    private static IReadOnlyList<StructuredDataEnum> ReadEnumArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataEnum.SerializedSize, context,
            static (row, context) => new StructuredDataEnum
            {
                EntryCount = row.ReadInt32(),
                ReservedEntryCount = row.ReadInt32(),
                EntriesPointer = ReadPointer<StructuredDataEnumEntry[]>(row, context)
            },
            static (value, cursor, context) =>
            {
                value.Entries = ReadEnumEntryArray(cursor, value.EntriesPointer.Untyped, value.EntryCount, context);
                return value;
            });

    private static IReadOnlyList<StructuredDataEnumEntry> ReadEnumEntryArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataEnumEntry.SerializedSize, context,
            static (row, context) => new StructuredDataEnumEntry
            {
                StringPointer = ReadXStringPointer(row, context),
                Index = row.ReadUInt16(),
                Padding = row.ReadUInt16()
            },
            static (value, cursor, context) => new StructuredDataEnumEntry
            {
                StringPointer = value.StringPointer,
                String = context.PointerReader.LoadXString(cursor, value.StringPointer),
                Index = value.Index,
                Padding = value.Padding
            });

    private static IReadOnlyList<StructuredDataStruct> ReadStructArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataStruct.SerializedSize, context,
            static (row, context) => new StructuredDataStruct
            {
                PropertyCount = row.ReadInt32(),
                PropertiesPointer = ReadPointer<StructuredDataStructProperty[]>(row, context),
                Size = row.ReadInt32(),
                BitOffset = row.ReadUInt32()
            },
            static (value, cursor, context) =>
            {
                value.Properties = ReadStructPropertyArray(cursor, value.PropertiesPointer.Untyped, value.PropertyCount, context);
                return value;
            });

    private static IReadOnlyList<StructuredDataStructProperty> ReadStructPropertyArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataStructProperty.SerializedSize, context,
            static (row, context) => new StructuredDataStructProperty
            {
                NamePointer = ReadXStringPointer(row, context),
                Type = ReadStructuredDataType(row),
                Offset = row.ReadUInt32()
            },
            static (value, cursor, context) => new StructuredDataStructProperty
            {
                NamePointer = value.NamePointer,
                Name = context.PointerReader.LoadXString(cursor, value.NamePointer),
                Type = value.Type,
                Offset = value.Offset
            });

    private static IReadOnlyList<StructuredDataIndexedArray> ReadIndexedArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataIndexedArray.SerializedSize, context,
            static (row, _) => new StructuredDataIndexedArray
            {
                ArraySize = row.ReadInt32(),
                ElementType = ReadStructuredDataType(row),
                ElementSize = row.ReadUInt32()
            });

    private static IReadOnlyList<StructuredDataEnumedArray> ReadEnumedArray(
        FastFileCursor cursor, XPointerReference pointer, int count, DbLoadExecutionContext context) =>
        ReadRows(cursor, pointer, count, StructuredDataEnumedArray.SerializedSize, context,
            static (row, _) => new StructuredDataEnumedArray
            {
                EnumIndex = row.ReadInt32(),
                ElementType = ReadStructuredDataType(row),
                ElementSize = row.ReadUInt32()
            });

    private static StructuredDataType ReadStructuredDataType(FastFileCursor cursor)
    {
        return new StructuredDataType
        {
            Type = (StructuredDataTypeCategory)cursor.ReadInt32(),
            UnionValue = cursor.ReadInt32()
        };
    }

    private static XPointer<T> ReadPointer<T>(
        FastFileCursor cursor,
        DbLoadExecutionContext context)
    {
        return context.PointerReader.ReadPointer<T>(cursor, XPointerResolutionMode.Direct);
    }

    private static XPointer<string> ReadXStringPointer(
        FastFileCursor cursor,
        DbLoadExecutionContext context)
    {
        return context.PointerReader.ReadPointer<string>(cursor, XPointerResolutionMode.Direct);
    }

    private static void AlignStream(
        FastFileCursor cursor,
        DbLoadExecutionContext context,
        int alignment)
    {
        context.Blocks.AlignCurrent(alignment);
    }
}
