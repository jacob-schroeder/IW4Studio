using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Bytecode publishes through a non-XAsset alias cell, separate from the
// shader provider identity.
internal sealed class MaterialShaderLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        MaterialShaderAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        var kind = definition.Kind;
        string label = kind switch
        {
            MaterialShaderKind.Vertex => "MaterialVertexShader",
            MaterialShaderKind.Pixel => "MaterialPixelShader",
            _ => throw new InvalidDataException($"Unsupported material shader kind {kind}.")
        };
        byte[] tail = definition.LoadDefTail
            ?? throw new InvalidDataException($"{label} load-definition tail cannot be null.");
        int size = MaterialShaderAsset.GetLoadDefTailSize(kind);
        if (size != tail.Length)
            throw new InvalidDataException($"{label} requires exactly {size} trailing program byte(s).");

        var code = definition.DataMemory;
        bool hasPointer = definition.DataPointer.Type != PointerType.Null;
        string name = originalSerializedName;
        if (name.StartsWith(','))
        {
            if (hasPointer || definition.DataSize != 0 || code != null || tail.AsSpan().ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"A comma-prefixed {label} provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, MaterialShaderAsset.GetAssetType(kind), name, freeze);
        }
        int length = code?.Length ?? 0;
        if (length != definition.DataSize)
            throw new InvalidDataException($"{label} declares {definition.DataSize} bytecode byte(s), but retains {length}.");
        if (code == null && hasPointer)
            throw new InvalidDataException($"{label} retains a non-null bytecode pointer without semantic bytes.");

        string path = label + ".Bytecode";
        LinkAliasCellSymbol? alias = null;
        LinkStorageSymbol? reservation = null;
        if (code is { } bytecode)
        {
            reservation = MaterialShaderVertexReservation.Create(kind, bytecode.Span, path);
            alias = freeze.FreezeAliasCellStorage(definition.DataPointer.Untyped, bytecode.Span, XFileBlockType.TEMP, 16, null, path);
        }
        var header = new LinkTemplateWriter(MaterialShaderAsset.GetSerializedSize(kind));
        header.Skip(8);
        header.WriteUInt32((uint)length);
        header.WriteBytes(tail);
        return new MaterialShaderLinkPlan(key, name, freeze.FreezeProviderName(name, 0, "Asset.Name"),
            header.Complete(), path, alias, reservation);
    }

    MaterialShaderLinkPlan(AssetKey key, string name, LinkStorageSymbol text, byte[] header,
        string path, LinkAliasCellSymbol? alias, LinkStorageSymbol? reservation) : base(key, name, text)
    {
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, header, 4, owner =>
        {
            var ops = new List<LinkOperation> { NameOperation(owner, 0) };
            if (alias is { } cell)
                ops.Add(new AliasCellStorageLinkOperation(new LinkStorageCell(owner, 4), cell, path, reservation));
            return ops;
        });
    }
}

// Technique, declaration, argument and literal storage are direct children.
// Shader fields resolve selected providers instead.
internal sealed class MaterialTechniqueSetLinkPlan : AssetLinkPlan
{
    const string Slots = "MaterialTechniqueSet.TechniqueSlots";
    const XFileBlockType Block = XFileBlockType.LARGE;
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        MaterialTechniqueSetAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        string name = originalSerializedName;
        var format = definition.WorldVertexFormat;
        if (name.StartsWith(','))
        {
            if ((byte)format != 0)
                throw new InvalidDataException("A comma-prefixed MaterialTechniqueSet provider must have a zeroed reference body.");
            if (ReadSlots(definition.TechniqueSlots).Any(slot => slot.Technique is not null || slot.Pointer.Type != PointerType.Null))
                throw new InvalidDataException("A comma-prefixed MaterialTechniqueSet provider cannot contain techniques.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.Techset, name, freeze);
        }
        var text = freeze.FreezeProviderName(name, 0, "Asset.Name");
        if (!Enum.IsDefined(format))
            throw new InvalidDataException($"Unsupported MaterialTechniqueSet world vertex format {format}.");
        return new MaterialTechniqueSetLinkPlan(key, name, text, (byte)format, ReadSlots(definition.TechniqueSlots), freeze);
    }

    static MaterialTechniqueSlot[] ReadSlots(IReadOnlyList<MaterialTechniqueSlot> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int slotCount = (int)MaterialTechniqueType.Count;
        if (source.Count == 0) return [];
        if (source.Count != slotCount)
            throw new InvalidDataException($"MaterialTechniqueSet requires exactly {slotCount} technique slots.");
        var result = new MaterialTechniqueSlot[slotCount];
        for (int i = 0; i < slotCount; i++)
        {
            var slot = source[i] ?? throw new InvalidDataException($"{Slots}[{i}] cannot be null.");
            if (i != slot.Index)
                throw new InvalidDataException($"{Slots}[{i}] declares slot {slot.Index}.");
            result[i] = slot;
        }
        return result;
    }

    MaterialTechniqueSetLinkPlan(AssetKey key, string name, LinkStorageSymbol text, byte format,
        MaterialTechniqueSlot[] slots, LinkAssetFreezeScope scope) : base(key, name, text)
    {
        byte[] data = new byte[MaterialTechniqueSetAsset.SerializedSize];
        data[4] = format;
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, data, 4, Links);

        IEnumerable<LinkOperation> Links(LinkStorageSymbol owner)
        {
            yield return NameOperation(owner, 0);
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot.Technique is { } body)
                {
                    string path = $"{Slots}[{i}]";
                    var target = Technique(scope, slot.Pointer.Untyped, body, path);
                    yield return Point(owner, checked(8 + 4 * i), target, path);
                }
                else if (slot.Pointer.Type != PointerType.Null)
                    throw new InvalidDataException($"{Slots}[{i}] has no semantic technique body.");
            }
        }
    }

    static DirectStorageLinkOperation Point(LinkStorageSymbol owner, int pos, LinkStorageTarget target, string path)
        => new(new LinkStorageCell(owner, pos), target.View, target.CanMaterializeRoot, path);

    static T[] Copy<T>(IReadOnlyList<T>? items, string path) where T : class
    {
        if (items == null) throw new InvalidDataException($"{path} cannot be null.");
        return items.Select((item, i) => item ?? throw new InvalidDataException($"{path}[{i}] cannot be null.")).ToArray();
    }

    static LinkStorageTarget Technique(LinkAssetFreezeScope scope, XPointerReference pointer,
        MaterialTechniqueAsset technique, string path)
    {
        var rows = Copy(technique.Passes, path + ".Passes");
        int passCount = rows.Length;
        if (passCount > ushort.MaxValue)
            throw new InvalidDataException($"{path} contains too many passes for its UInt16 count.");
        if (technique.PassCount != passCount)
            throw new InvalidDataException($"{path}.PassCount declares {technique.PassCount}, but retains {passCount} pass(es).");
        var text = scope.FreezeOptionalXString(technique.Name, technique.NamePointer.Untyped, path + ".Name");
        var header = new LinkTemplateWriter(MaterialTechniqueAsset.SerializedSize);
        header.Skip(4);
        header.WriteUInt16((ushort)technique.Flags);
        header.WriteUInt16((ushort)passCount);
        return scope.FreezeStorage(pointer, header.Complete(), Block, 4, (owner, start) =>
        {
            var links = new List<LinkOperation>(2);
            if (passCount > 0)
            {
                string field = path + ".Passes";
                var table = scope.FreezeTechniquePassTable(owner, Passes(scope, rows, field), field);
                links.Add(new MaterializeStorageLinkOperation(table, field));
            }
            if (text != null)
                links.Add(XStringOperation(owner, start, text, path + ".Name"));
            return links;
        }, path);
    }

    static LinkStorageSymbol Passes(LinkAssetFreezeScope scope, MaterialPassAsset[] rows, string field)
    {
        int stride = MaterialPassAsset.SerializedSize;
        var data = new byte[checked(stride * rows.Length)];
        var links = new List<Func<LinkStorageSymbol, LinkOperation>>();
        for (int i = 0; i < rows.Length; i++)
        {
            var pass = rows[i];
            string path = $"{field}[{i}]";
            int pos = i * stride;
            IReadOnlyList<MaterialShaderArgumentAsset> args = pass.Args
                ?? throw new InvalidDataException($"{path}.Args cannot be null.");
            int argumentCount = pass.StableArgCount + pass.PerObjArgCount + pass.PerPrimArgCount;
            if (argumentCount != args.Count)
                throw new InvalidDataException($"{path} declares {argumentCount} shader argument(s), but retains {args.Count}.");

            if (pass.VertexDeclaration is { } decl)
            {
                string route = path + ".VertexDeclaration";
                IReadOnlyList<MaterialVertexStreamRouting> routing = decl.Routing
                    ?? throw new InvalidDataException($"{route}.Routing cannot be null.");
                int count = MaterialVertexDeclarationAsset.RoutingCount;
                if (routing.Count != count)
                    throw new InvalidDataException($"{route} requires exactly {count} routing pairs.");
                var writer = new LinkTemplateWriter(MaterialVertexDeclarationAsset.SerializedSize);
                writer.WriteByte(decl.StreamCount);
                writer.WriteByte(decl.HasOptionalSourceRaw);
                foreach (var pair in routing)
                {
                    writer.WriteByte((byte)pair.Source);
                    writer.WriteByte((byte)pair.Dest);
                }
                var target = scope.FreezeStorage(pass.VertexDeclPointer.Untyped, writer.Complete(), Block, 4, null, route);
                links.Add(table => Point(table, pos, target, route));
            }
            if (FreezeProviderDependency(pass.VertexShaderPointer.Untyped, pass.VertexShader,
                    XAssetType.VertexShader, path + ".VertexShader") is { } vertex)
                links.Add(table => ProviderOperation(table, pos + 4, vertex));
            if (FreezeProviderDependency(pass.PixelShaderPointer.Untyped, pass.PixelShader,
                    XAssetType.PixelShader, path + ".PixelShader") is { } pixel)
                links.Add(table => ProviderOperation(table, pos + 8, pixel));
            if (argumentCount > 0)
            {
                string list = path + ".Args";
                var values = Arguments(scope, pass.ArgsPointer.Untyped, Copy(args, list), list);
                links.Add(table => Point(table, pos + 20, values, list));
            }
            data[pos + 12] = pass.PerPrimArgCount;
            data[pos + 13] = pass.PerObjArgCount;
            data[pos + 14] = pass.StableArgCount;
            data[pos + 15] = (byte)pass.CustomSamplerFlags;
            data[pos + 16] = (byte)pass.PrecompiledVertexShader;
        }
        return LinkStorageSymbol.SourceBytes(Block, data, 4, table => links.Select(make => make(table)));
    }

    static LinkStorageTarget Arguments(LinkAssetFreezeScope scope, XPointerReference pointer,
        MaterialShaderArgumentAsset[] args, string field)
    {
        var writer = new LinkTemplateWriter(checked(8 * args.Length));
        var literals = new List<(int Offset, LinkStorageTarget Value, string Field)>();
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            bool literal = arg.Type is MaterialShaderArgumentType.LiteralPixelConst or MaterialShaderArgumentType.LiteralVertexConst;
            if (literal != arg.LiteralConstant.HasValue)
                throw new InvalidDataException($"{field}[{i}] must retain a Float4 exactly when its type is literal.");
            writer.WriteUInt16((ushort)arg.Type);
            writer.WriteUInt16(arg.Dest);
            if (arg.LiteralConstant is not { } literalValue)
            {
                writer.WriteInt32(arg.ArgumentRaw);
                continue;
            }
            writer.Skip(4);
            string path = $"{field}[{i}].LiteralConstant";
            var bytes = new LinkTemplateWriter(16);
            bytes.WriteSingle(literalValue.X);
            bytes.WriteSingle(literalValue.Y);
            bytes.WriteSingle(literalValue.Z);
            bytes.WriteSingle(literalValue.W);
            var target = scope.FreezeStorage(arg.ArgumentPointer, bytes.Complete(), Block, 16, null, path);
            literals.Add((8 * i + 4, target, path));
        }
        return scope.FreezeStorage(pointer, writer.Complete(), Block, 4, (owner, start) =>
            literals.Select(entry => Point(owner, checked(start + entry.Offset), entry.Value, entry.Field)), field);
    }
}
