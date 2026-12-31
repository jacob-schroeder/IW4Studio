using IW4.Game.Assets.TechniqueSet;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Runtime.Database;

namespace IW4.Loaders.Assets.TechniqueSet;

// The native pixel and vertex wrappers enter TEMP before resolving their asset pointers, including
// packed and insert cases.
public sealed class MaterialShaderLoader
{
    static readonly MaterialShaderAssetLoader Pixel = new(MaterialShaderKind.Pixel), Vertex = new(MaterialShaderKind.Vertex);

    static MaterialShaderAssetLoader Select(MaterialShaderKind kind) => kind switch
    {
        MaterialShaderKind.Vertex => Vertex,
        MaterialShaderKind.Pixel => Pixel,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public MaterialShaderAsset LoadFromAssetPointer(FastFileCursor cursor, XPointerReference pointer,
        MaterialShaderKind kind, DbLoadExecutionContext context)
    {
        var handler = Select(kind);
        using var stage = new AssetBlock(context, XFileBlockType.TEMP);
        return handler.LoadFromAssetPointer(cursor, pointer, context);
    }

    public MaterialShaderAsset? LoadFromPointer(FastFileCursor cursor, XPointerReference pointer,
        MaterialShaderKind kind, DbLoadExecutionContext context)
    {
        var handler = Select(kind);
        using var stage = new AssetBlock(context, XFileBlockType.TEMP);
        return handler.LoadFromPointer(cursor, pointer, context);
    }
}

internal sealed class MaterialShaderAssetLoader(MaterialShaderKind kind)
    : XAssetLoader<MaterialShaderAsset>(MaterialShaderAsset.GetAssetType(kind),
        MaterialShaderAsset.GetSerializedSize(kind), GetDisplayName(kind))
{
    internal static string GetDisplayName(MaterialShaderKind kind) => kind == MaterialShaderKind.Pixel
        ? "MaterialPixelShader" : kind == MaterialShaderKind.Vertex
            ? "MaterialVertexShader" : throw new ArgumentOutOfRangeException(nameof(kind), kind, null);

    protected override MaterialShaderAsset? HandleUnresolvedReference(XPointerReference pointer,
        DbLoadExecutionContext context, bool requireAsset) =>
        requireAsset ? base.HandleUnresolvedReference(pointer, context, true) : null;

    protected override MaterialShaderAsset LoadInline(FastFileCursor cursor, XPointerReference pointer,
        DbLoadExecutionContext context)
    {
        var occurrence = context.BeginProviderRegistration(pointer);
        var shader = ReadInlineBody(cursor, pointer, context);
        return RegisterAsset(shader, occurrence, context);
    }

    protected override MaterialShaderAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        int start = cursor.Offset;
        var header = OpenRoot(cursor, expectedRootAddress, context, out var bytes);
        var text = header.Direct<string>(context);
        var program = new MaterialShaderProgram(bytes.Span[header.Offset..], kind);
        var code = context.PointerReader.ReadCell(header, XPointerResolutionMode.AliasCell);
        uint size = program.LoadDef.ByteCount;
        var tail = program.LoadDefTail.ToArray();

        // The shader root stays in TEMP while its name and program definition load under LARGE.
        using var strings = new AssetBlock(context);
        return new MaterialShaderAsset
        {
            Kind = kind, RuntimeAddress = expectedRootAddress, Offset = start,
            NamePointer = text, Name = context.PointerReader.LoadXString(cursor, text),
            DataPointer = code.AsPointer<MaterialShaderBytecode>(), DataSize = size,
            LoadDefTail = tail, DataMemory = ReadProgram(cursor, context, size, code)
        };
    }

    ReadOnlyMemory<byte>? ReadProgram(FastFileCursor source, DbLoadExecutionContext db, uint size, XPointerReference code)
    {
        if (size > int.MaxValue)
            throw new InvalidDataException($"{AssetName} bytecode size 0x{size:X} does not fit in this reader.");

        // The native program reader nests a TEMP scope for bytecode inside the active LARGE scope.
        using var block = new AssetBlock(db, XFileBlockType.TEMP);
        int length = (int)size;
        switch (code.Type)
        {
            case PointerType.Null: return null;
            case PointerType.Insert:
            case PointerType.Inline:
                return AssetData.InlineBytes(db, source, code, length, 16, out _, retain: true);
            case PointerType.Offset:
                var reader = db.PointerReader;
                if (code.ResolutionMode != XPointerResolutionMode.AliasCell)
                {
                    reader.ValidateOffsetPointerRange<MaterialShaderBytecode>(code, length, AssetName + "Bytecode");
                    return code.PackedAddress is { } address ? db.Blocks.ReadBytes(address, length) : (ReadOnlyMemory<byte>?)null;
                }
                int raw = reader.ReadValidatedAliasCellRaw<MaterialShaderBytecode>(code, length, AssetName + "Bytecode");
                if (raw == 0) return null;
                if (!XPointerCodec.TryDecodeBlockAddress(raw, out var target))
                    throw new InvalidDataException($"Shader bytecode alias cell resolved to non-block pointer 0x{raw:X8}.");
                return db.Blocks.ReadBytes(target, length);
            default:
                throw AssetData.Unsupported(code, AssetName + " bytecode");
        }
    }
}

public sealed class MaterialTechniqueSetLoader()
    : XAssetLoader<MaterialTechniqueSetAsset>(XAssetType.Techset, MaterialTechniqueSetAsset.SerializedSize, "MaterialTechniqueSet")
{
    protected override MaterialTechniqueSetAsset RegisterAsset(MaterialTechniqueSetAsset asset,
        ProviderRegistrationOccurrence providerRegistration, DbLoadExecutionContext context) =>
        context.DB_AddXAsset(asset, providerRegistration);

    protected override MaterialTechniqueSetAsset ReadBody(FastFileCursor cursor, XBlockAddress targetAddress,
        DbLoadExecutionContext context)
    {
        int start = cursor.Offset;
        var header = OpenRoot(cursor, targetAddress, context);
        var pointers = context.PointerReader;
        var text = header.Direct<string>(context);
        var format = (MaterialWorldVertexFormat)header.ReadByte();
        header.Align(4);
        var cells = new XPointerReference[(int)MaterialTechniqueType.Count];
        for (int i = 0; i < cells.Length; ++i)
            cells[i] = pointers.ReadCell(header, XPointerResolutionMode.Direct);
        CheckRoot(header);

        using var large = new AssetBlock(context);
        var graph = new TechniqueReader(cursor, context);
        var title = pointers.LoadXString(cursor, text);
        var result = new MaterialTechniqueSlot[cells.Length];
        for (int i = 0; i < result.Length; ++i)
        {
            var cell = cells[i];
            var value = graph.Technique(cell);
            result[i] = new((MaterialTechniqueType)i, cell.AsPointer<MaterialTechniqueAsset>(), value);
        }
        return new MaterialTechniqueSetAsset
        {
            RuntimeAddress = targetAddress, Offset = start, Name = title,
            NamePointer = text, TechniqueSlots = result, WorldVertexFormat = format
        };
    }
}

internal sealed class TechniqueReader(FastFileCursor input, DbLoadExecutionContext db)
{
    const XPointerResolutionMode Direct = XPointerResolutionMode.Direct;
    static readonly MaterialShaderLoader Shaders = new();

    FastFileCursor Table(int size, out XBlockAddress address) =>
        new(db.Blocks.LoadBorrowed(input, size, out address), address);

    internal MaterialTechniqueAsset? Technique(XPointerReference cell)
    {
        var reader = db.PointerReader;
        if (cell.Type == PointerType.Null) return null;
        if (cell.Type == PointerType.Offset)
        {
            reader.ValidateOffsetPointerRange<MaterialTechniqueAsset>(cell, 8, "MaterialTechnique");
            return db.ResolveMaterialTechnique(cell);
        }
        if (!reader.HasInlinePayload(cell))
            throw new InvalidDataException($"MaterialTechnique pointer 0x{cell.Raw:X8} is neither null, packed direct, nor a supported inline sentinel.");

        reader.PatchInlinePointerCell(cell, 4);
        int start = input.Offset;
        var root = Table(8, out var address);
        var text = reader.ReadPointer<string>(root, Direct);
        var flags = (MaterialTechniqueFlags)root.ReadUInt16();
        var count = root.ReadUInt16();
        AssetData.Check("MaterialTechnique", root.Offset, 8);

        // Child offsets can reference data materialized by an earlier pass.
        var passes = new MaterialPassAsset[count];
        for (int i = 0; i < count; ++i) passes[i] = Pass();
        foreach (var pass in passes)
        {
            pass.VertexDeclaration = Declaration(pass.VertexDeclPointer.Untyped);
            pass.VertexShader = Shaders.LoadFromPointer(input, pass.VertexShaderPointer.Untyped, MaterialShaderKind.Vertex, db);
            pass.PixelShader = Shaders.LoadFromPointer(input, pass.PixelShaderPointer.Untyped, MaterialShaderKind.Pixel, db);
            pass.Args = Arguments(pass.ArgsPointer.Untyped, pass.PerPrimArgCount + pass.PerObjArgCount + pass.StableArgCount);
        }
        return db.RegisterMaterialTechnique(address, new MaterialTechniqueAsset
        {
            Offset = start, NamePointer = text, Name = reader.LoadXString(input, text),
            Flags = flags, Passes = passes, PassCount = count
        });
    }

    MaterialPassAsset Pass()
    {
        int start = input.Offset;
        var data = Table(24, out _);
        var reader = db.PointerReader;
        XPointer<MaterialShaderAsset> Shader() => reader.ReadPointer<MaterialShaderAsset>(data, XPointerResolutionMode.AliasCell);
        XPointer<MaterialShaderArgumentAsset[]> ArgumentTable()
        {
            data.Skip(3);
            return reader.ReadDeferredPointer<MaterialShaderArgumentAsset[]>(data, Direct);
        }

        var pass = new MaterialPassAsset
        {
            Offset = start,
            VertexDeclPointer = reader.ReadDeferredPointer<MaterialVertexDeclarationAsset>(data, Direct),
            VertexShaderPointer = Shader(), PixelShaderPointer = Shader(),
            PerPrimArgCount = data.ReadByte(), PerObjArgCount = data.ReadByte(), StableArgCount = data.ReadByte(),
            CustomSamplerFlags = (MaterialCustomSamplerFlags)data.ReadByte(),
            PrecompiledVertexShader = (MaterialPrecompiledVertexShader)data.ReadByte(),
            ArgsPointer = ArgumentTable()
        };
        AssetData.Check("MaterialPass", data.Offset, 24);
        return pass;
    }

    MaterialVertexDeclarationAsset? Declaration(XPointerReference cell)
    {
        int size = MaterialVertexDeclarationAsset.SerializedSize;
        if (cell.Type == PointerType.Offset)
        {
            db.PointerReader.ValidateOffsetPointerRange<MaterialVertexDeclarationAsset>(cell, size, "MaterialVertexDeclaration");
            return db.ResolveMaterialVertexDeclaration(cell);
        }
        if (cell.Type is not (PointerType.Inline or PointerType.Insert)) return null;

        var data = new FastFileCursor(AssetData.InlineBytes(db, input, cell, size, 4, out var at), at);
        byte count = data.ReadByte(), optional = data.ReadByte();
        var routes = new MaterialVertexStreamRouting[MaterialVertexDeclarationAsset.RoutingCount];
        for (int i = 0; i < routes.Length; ++i)
            routes[i] = new((MaterialStreamSource)data.ReadByte(), (MaterialStreamDestination)data.ReadByte());
        AssetData.Check("MaterialVertexDeclaration", data.Offset, size);
        return db.RegisterMaterialVertexDeclaration(at, new MaterialVertexDeclarationAsset
        {
            Routing = routes, StreamCount = count, HasOptionalSourceRaw = optional
        });
    }

    MaterialShaderArgumentAsset[] Arguments(XPointerReference cell, int count)
    {
        if (count < 0) throw new InvalidDataException($"Invalid negative shader arg count {count}.");
        int size = checked(count * 8);
        var reader = db.PointerReader;
        if (!reader.HasInlinePayload(cell))
        {
            reader.ValidateOffsetPointerRange<MaterialShaderArgumentAsset[]>(cell, size, "MaterialShaderArgument[]");
            return [];
        }
        reader.PatchInlinePointerCell(cell, 4);
        var data = Table(size, out _);
        var result = new MaterialShaderArgumentAsset[count];
        var literals = new List<(int, XPointerReference)>();
        for (int i = 0; i < count; ++i)
        {
            int start = data.Offset;
            var kind = (MaterialShaderArgumentType)data.ReadUInt16();
            ushort dest = data.ReadUInt16();
            XPointerReference value;
            if (kind is MaterialShaderArgumentType.LiteralPixelConst or MaterialShaderArgumentType.LiteralVertexConst)
            {
                value = reader.ReadCell(data, Direct);
                literals.Add((i, value));
            }
            else value = XPointerReference.FromRaw(data.ReadInt32(), Direct, data.AddressAt(start + 4));

            AssetData.Check("MaterialShaderArgument", data.Offset - start, 8);
            result[i] = new(input.Offset - size + start, kind, dest, value.Raw, LiteralConstant: null, ArgumentPointer: value);
        }
        foreach (var (index, value) in literals)
            result[index] = result[index] with { LiteralConstant = Literal(value) };
        return result;
    }

    MaterialShaderLiteralConstant? Literal(XPointerReference cell)
    {
        if (cell.Type == PointerType.Null) return null;
        FastFileCursor data;
        if (cell.PackedAddress is { } address)
        {
            db.PointerReader.ValidateOffsetPointerRange<MaterialShaderLiteralConstant>(cell, 16, "MaterialShaderLiteralConstant");
            data = new(db.Blocks.ReadBytes(address, 16), address);
        }
        else if (cell.Type is PointerType.Inline or PointerType.Insert)
            data = new(AssetData.InlineBytes(db, input, cell, 16, 16, out var at), at);
        else return null;

        var vector = new MaterialShaderLiteralConstant(data.ReadSingle(), data.ReadSingle(), data.ReadSingle(), data.ReadSingle());
        AssetData.Check("MaterialShaderLiteralConstant", data.Offset, 16);
        return vector;
    }
}
