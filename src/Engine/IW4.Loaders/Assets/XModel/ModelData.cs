using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Assets.Physics;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using Bounds = IW4.Game.Math.Bounds;
using Vec3 = IW4.Game.Math.Vec3;
using PhysCollmapAsset = IW4.Game.Assets.Physics.PhysCollmapAsset;
using PhysPresetAsset = IW4.Game.Assets.Physics.PhysPresetAsset;
using XModelAsset = IW4.Game.Assets.XModel.XModelAsset;
using XModelSurfsAsset = IW4.Game.Assets.XModel.XModelSurfsAsset;
using static IW4.Loaders.Assets.XModel.XModelPayloadReader;

namespace IW4.Loaders.Assets.XModel;

internal static class XModelPayloadReader
{
    internal static XPointer<T> ReadPointer<T>(FastFileCursor cursor, DbLoadExecutionContext context,
        XPointerResolutionMode mode) => context.PointerReader.ReadDeferredPointer<T>(cursor, mode);

    internal static XPointer<string> ReadXStringPointer(FastFileCursor cursor, DbLoadExecutionContext context) =>
        context.PointerReader.ReadDeferredPointer<string>(cursor, XPointerResolutionMode.Direct);

    internal static string? ReadXString(FastFileCursor cursor, XPointer<string> pointer, DbLoadExecutionContext context)
        => context.PointerReader.LoadXString(cursor, pointer);

    internal static Vec3 ReadVec3(FastFileCursor cursor) =>
        new() { X = cursor.ReadSingle(), Y = cursor.ReadSingle(), Z = cursor.ReadSingle() };

    internal static void RequireExactByteCount(ReadOnlyMemory<byte> bytes, int count, int stride, string rowName)
    {
        int size = checked(stride * count);
        if (size != bytes.Length)
            throw new InvalidDataException($"{rowName} array expected 0x{size:X} byte(s), got 0x{bytes.Length:X}.");
    }

    internal static ReadOnlyMemory<byte> ReadRawBytes(FastFileCursor cursor, XPointerReference pointer,
        int byteCount, int alignment, DbLoadExecutionContext context, out XBlockAddress? runtimeAddress, bool retain = false)
    {
        if (byteCount < 0) throw new InvalidDataException($"Invalid negative byte count {byteCount}.");
        runtimeAddress = null;
        if (pointer.Type == PointerType.Null) return default;
        var reader = context.PointerReader;
        if (reader.HasInlinePayload(pointer))
        {
            runtimeAddress = reader.PatchInlinePointerCell(pointer, alignment);
            return context.Blocks.LoadPayload(cursor, byteCount, retain);
        }
        reader.ValidateOffsetPointerRange<byte[]>(pointer, byteCount, "byte[]");
        runtimeAddress = pointer.PackedAddress;
        return runtimeAddress is { } address ? context.Blocks.ReadBytes(address, byteCount) : ReadOnlyMemory<byte>.Empty;
    }

    internal static IReadOnlyList<ushort> ReadUInt16Array(FastFileCursor cursor, XPointerReference pointer,
        int count, DbLoadExecutionContext context, out XBlockAddress? runtimeAddress) =>
        ReadUInt16Values(ReadRawBytes(cursor, pointer, checked(2 * count), 2, context, out runtimeAddress));

    internal static IReadOnlyList<ushort> ReadUInt16Values(ReadOnlyMemory<byte> bytes)
    {
        var source = new FastFileCursor(bytes);
        var data = new ushort[bytes.Length / 2];
        for (int index = 0; index < data.Length; ++index) data[index] = source.ReadUInt16();
        return data;
    }
}

// The canonical XModel receives LOD surface fixups after registration and before its TEMP staging scope ends.
public sealed class XModelLoader() : XAssetLoader<XModelAsset>(XAssetType.XModel, 0x120, "XModel")
{
    readonly MaterialLoader materials = new();
    readonly PhysPresetLoader presets = new();
    readonly PhysCollmapLoader maps = new();
    const XPointerResolutionMode Alias = XPointerResolutionMode.AliasCell;

    protected override XModelAsset RegisterAsset(XModelAsset asset, ProviderRegistrationOccurrence providerRegistration,
        DbLoadExecutionContext context) => context.DB_AddXAsset(asset, providerRegistration);

    protected override XModelAsset ReadBody(FastFileCursor cursor, XBlockAddress targetAddress, DbLoadExecutionContext context)
    {
        int start = cursor.Offset;
        var root = OpenRoot(cursor, targetAddress, context, out var bytes);
        XPointer<T> Pointer<T>(XPointerResolutionMode mode = XPointerResolutionMode.Direct) => ReadPointer<T>(root, context, mode);
        var title = Pointer<string>();
        byte bones = root.ReadByte(), roots = root.ReadByte(), surfaces = root.ReadByte();
        var ramp = (XModelLodRampType)root.ReadByte();
        float scale = root.ReadSingle();
        var fixedParts = Mask(root);
        var names = Pointer<ushort[]>();
        var parents = Pointer<byte[]>();
        var rotations = Pointer<short[]>();
        var translations = Pointer<float[]>();
        var classes = Pointer<byte[]>();
        var transforms = Pointer<byte[]>();
        var handles = Pointer<XPointer<MaterialAsset>[]>();
        int firstLod = root.Offset;
        root.Skip(4 * 40);
        byte loaded = root.ReadByte(), levels = root.ReadByte(), collisionLod = root.ReadByte();
        var flags = (XModelFlags)root.ReadByte();
        var collision = Pointer<byte[]>();
        int count = root.ReadInt32(), contents = root.ReadInt32();
        var info = Pointer<byte[]>();
        float radius = root.ReadSingle();
        var bounds = Box(root);
        var mips = Pointer<ushort[]>();
        int memory = root.ReadInt32();
        var preset = Pointer<PhysPresetAsset>(Alias);
        var map = Pointer<PhysCollmapAsset>(Alias);
        CheckRoot(root);

        using var large = new AssetBlock(context);
        int parts = Math.Max(0, bones - roots);
        IReadOnlyList<byte> Payload(XPointerReference pointer, int size) =>
            DbStreamState.ReadOnlyBytes(ReadRawBytes(cursor, pointer, size, 1, context, out _, retain: true));
        T[] Rows<T>(XPointerReference pointer, int length, int stride, Func<FastFileCursor, T> decode, int align = 4)
        {
            var data = ReadRawBytes(cursor, pointer, checked(length * stride), align, context, out _);
            if (data.IsEmpty) return [];
            RequireExactByteCount(data, length, stride, typeof(T).Name);
            var rows = new T[length];
            var stream = new FastFileCursor(data);
            for (int i = 0; i < length; ++i)
            {
                rows[i] = decode(stream);
                int end = stride * (i + 1);
                if (stream.Offset < end) stream.Skip(end - stream.Offset);
            }
            return rows;
        }

        var name = ReadXString(cursor, title, context);
        var boneNames = Names(cursor, context, names.Untyped, bones);
        var parentData = Payload(parents.Untyped, parts);
        var quats = Rows(rotations.Untyped, parts * 4, 2, static row => unchecked((short)row.ReadUInt16()), 2);
        var trans = Rows(translations.Untyped, parts * 3, 4, static row => row.ReadSingle());
        var classification = Payload(classes.Untyped, bones);
        var matrices = Rows(transforms.Untyped, bones, DObjAnimMat.SerializedSize, static row =>
            new DObjAnimMat(new DObjQuat(row.ReadSingle(), row.ReadSingle(), row.ReadSingle(), row.ReadSingle()), ReadVec3(row), row.ReadSingle()));
        var refs = Handles(cursor, context, handles.Untyped, surfaces);
        var resolved = Array.ConvertAll(refs, pointer => materials.LoadFromPointer(cursor, pointer.Untyped, context));
        var lodData = new FastFileCursor(bytes, targetAddress);
        lodData.Skip(firstLod);
        var lods = new XModelLodInfo[4];
        for (int i = 0; i < lods.Length; ++i)
            lods[i] = Lod(cursor, context, lodData, targetAddress.Add(lodData.Offset));

        return new XModelAsset
        {
            RuntimeAddress = targetAddress, Offset = start, NamePointer = title, Name = name,
            NumBones = bones, NumRootBones = roots, NumSurfs = surfaces, SerializedNumSurfs = surfaces,
            LodRampType = ramp, Scale = scale, NoScalePartBits = fixedParts,
            BoneNamesPointer = names, BoneNames = boneNames, ParentListPointer = parents, ParentList = parentData,
            QuatsPointer = rotations, Quats = quats, TransPointer = translations, Trans = trans,
            PartClassificationPointer = classes, PartClassification = classification,
            BaseMatPointer = transforms, BaseMat = matrices, MaterialHandlesPointer = handles,
            MaterialPointers = refs, Materials = resolved, Lods = lods,
            MaxLoadedLod = loaded, NumLods = levels, CollLod = collisionLod, Flags = flags,
            CollSurfsPointer = collision, NumCollSurfs = count, Contents = contents,
            CollSurfs = Rows(collision.Untyped, count, XModelCollSurf.SerializedSize, static row =>
                new XModelCollSurf(Box(row), row.ReadInt32(), (CollisionContents)row.ReadInt32(), (CollisionSurfaceFlags)row.ReadInt32())),
            BoneInfoPointer = info,
            BoneInfo = Rows(info.Untyped, bones, XBoneInfo.SerializedSize, static row => new XBoneInfo(Box(row), row.ReadSingle())),
            Radius = radius, Bounds = bounds, InvHighMipRadiusPointer = mips,
            InvHighMipRadius = ReadUInt16Array(cursor, mips.Untyped, surfaces, context, out _), MemUsage = memory,
            PhysPresetPointer = preset, PhysPreset = presets.LoadFromPointer(cursor, preset.Untyped, context),
            PhysCollmapPointer = map, PhysCollmap = maps.LoadFromPointer(cursor, map.Untyped, context)
        };
    }

    static Bounds Box(FastFileCursor row) => new() { MidPoint = ReadVec3(row), HalfSize = ReadVec3(row) };

    static uint[] Mask(FastFileCursor row)
    {
        var bits = new uint[6];
        for (int index = 0; index < bits.Length; ++index) bits[index] = row.ReadUInt32();
        return bits;
    }

    static XModelLodInfo Lod(FastFileCursor source, DbLoadExecutionContext db, FastFileCursor fields, XBlockAddress address)
    {
        float distance = fields.ReadSingle();
        ushort count = fields.ReadUInt16(), index = fields.ReadUInt16();
        var pointer = ReadPointer<XModelSurfsAsset>(fields, db, Alias);
        var original = Mask(fields);
        var mask = (uint[])original.Clone();
        var cell = address.Add(36);
        int runtime = fields.ReadInt32();
        var owner = new XModelSurfsLoader(count).LoadFromPointer(source, pointer.Untyped, db);
        if (owner != null)
        {
            if (!db.TryGetCanonicalXModelSurfsEntry(owner, out var entry))
                throw new InvalidDataException($"XModelSurfs '{owner.Name}' has no canonical XAsset-pool entry.");
            var canonical = new FastFileCursor(entry.HeaderBytes);
            canonical.Skip(4);
            runtime = canonical.ReadInt32();
            canonical.Skip(4);
            mask = Mask(canonical);
            for (int wordIndex = 0; wordIndex < mask.Length; ++wordIndex)
                db.Blocks.WriteInt32(address.Add(12 + 4 * wordIndex), unchecked((int)mask[wordIndex]));
            db.Blocks.WriteInt32(cell, runtime);
        }
        return new XModelLodInfo
        {
            Dist = distance, SerializedNumSurfs = count, NumSurfs = count,
            SerializedSurfIndex = index, SurfIndex = index, PartBits = mask, SerializedPartBits = original,
            ModelSurfsPointer = pointer, ModelSurfs = owner,
            SurfsRuntimePointer = new XPointer<byte[]>(runtime, XPointerResolutionMode.Direct, cell)
        };
    }

    static XPointer<MaterialAsset>[] Handles(FastFileCursor source, DbLoadExecutionContext db, XPointerReference cell, int count)
    {
        if (count < 0) throw new InvalidDataException($"Invalid negative alias pointer array count {count}.");
        int length = checked(count * 4);
        if (cell.Type == PointerType.Null) return [];
        var reader = db.PointerReader;
        if (!reader.HasInlinePayload(cell))
        {
            reader.ValidateOffsetPointerRange<XPointer<MaterialAsset>[]>(cell, length, "MaterialAsset*[]");
            return [];
        }
        reader.PatchInlinePointerCell(cell, 4);
        var table = new FastFileCursor(db.Blocks.Load(source, length, out var at), at);
        var cells = new XPointer<MaterialAsset>[count];
        for (int i = 0; i < count; ++i) cells[i] = ReadPointer<MaterialAsset>(table, db, Alias);
        return cells;
    }

    static IReadOnlyList<ScriptStringReference> Names(FastFileCursor source, DbLoadExecutionContext db,
        XPointerReference pointer, int count)
    {
        if (count < 0) throw new InvalidDataException($"Invalid negative ScriptString array count {count}.");
        var data = ReadRawBytes(source, pointer, checked(2 * count), 2, db, out var runtime);
        if (data.IsEmpty) return [];
        if (runtime is not { } start)
            throw new InvalidDataException("XModel.BoneNames has no materialized destination address.");

        string view = $"ScriptString[{count}]";
        if (pointer.Type == PointerType.Offset && db.TryGetMaterializedView<ScriptStringReference[]>(start, view, out var known)
            && known != null) return known;

        var input = new FastFileCursor(data, start);
        var resolved = new ScriptStringReference[count];
        for (int i = 0; i < count; ++i)
        {
            var cell = start.Add(2 * i);
            resolved[i] = db.ZoneScriptStrings.Resolve(input.ReadUInt16(), cell, $"XModel.BoneNames[{i}]");
            db.Blocks.WriteUInt16(cell, resolved[i].RuntimeHandle.Value);
        }
        return db.RegisterMaterializedView(start, view, resolved, "XModel.BoneNames ScriptString[]");
    }
}
