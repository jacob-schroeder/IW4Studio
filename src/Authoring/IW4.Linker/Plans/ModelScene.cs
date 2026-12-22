using IW4.Game.Assets;
using IW4.Game.Assets.LightDef;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.XModel;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Freeze the image dependency by provider key so later edits cannot change this plan.
internal sealed class LightDefLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        LightDefAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var pad = definition.Pad09To0B;
        if (originalSerializedName.StartsWith(','))
        {
            if (pad is ([] or [0,0,0]) && definition.Image is null &&
                definition.ImagePointer.Raw == 0 && definition.SamplerState == MaterialSamplerState.None &&
                definition.LmapLookupStart == 0)
                return ExternalAssetLinkPlan.Create(key, XAssetType.LightDef, originalSerializedName, freeze);
            throw new InvalidDataException("A comma-prefixed LightDef provider must have a zeroed reference body.");
        }

        const string prefix = "LightDef padding at 0x09..0x0B ";
        if (pad is null) throw new InvalidDataException(prefix + "cannot be null.");
        if (pad.Length is not (0 or 3))
            throw new InvalidDataException(prefix + "must contain exactly three bytes.");
        var sampler = new byte[4];
        pad.CopyTo(sampler, 1);
        var image = FreezeProviderDependency(definition.ImagePointer.Untyped, definition.Image,
            XAssetType.Image, "LightDef.Image");
        sampler[0] = (byte)definition.SamplerState;
        return new LightDefLinkPlan(key, originalSerializedName, freeze, sampler, definition.LmapLookupStart, image);
    }

    private LightDefLinkPlan(AssetKey key, string name, LinkAssetFreezeScope scope,
        byte[] sampler, uint lookup, AssetDependency? image) : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        var data = new LinkTemplateWriter(LightDefAsset.SerializedSize);
        data.Skip(8);
        data.WriteBytes(sampler);
        data.WriteUInt32(lookup);
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, data.Complete(), 4, Links);
        IEnumerable<LinkOperation> Links(LinkStorageSymbol owner)
        {
            yield return NameOperation(owner, 0);
            if (image is { } target) yield return ProviderOperation(owner, 4, target);
        }
    }
}

// Imported definitions retain wire scalar bits captured before DB
// canonicalization. Authored definitions use their semantic fields.
internal sealed class XModelLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        XModelAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!originalSerializedName.StartsWith(','))
            return new XModelLinkPlan(key, originalSerializedName, definition, freeze);
        Check(Empty(definition), "A comma-prefixed XModel provider must have a zeroed reference body.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.XModel, originalSerializedName, freeze);
    }

    static bool Empty(XModelAsset model)
    {
        static bool Zero(float value) => BitConverter.SingleToInt32Bits(value) == 0;
        static bool Origin(Vec3 vector) => Zero(vector.X) && Zero(vector.Y) && Zero(vector.Z);
        static bool Blank(IReadOnlyList<uint> bits) => bits.All(word => word == 0) && bits.Count is 0 or 6;
        bool lods = model.Lods.Count is 0 or 4 && model.Lods.All(lod =>
            Zero(lod.Dist) && lod.NumSurfs == 0 && lod.SurfIndex == 0 && Blank(lod.PartBits) &&
            lod.ModelSurfsPointer.Type == PointerType.Null && lod.ModelSurfs is null);
        return model.NumBones == 0 && model.NumRootBones == 0 && model.NumSurfs == 0 &&
            model.LodRampType == XModelLodRampType.Rigid && Zero(model.Scale) && Blank(model.NoScalePartBits) &&
            model.BoneNames.Count == 0 && model.ParentList.Count == 0 && model.Quats.Count == 0 &&
            model.Trans.Count == 0 && model.PartClassification.Count == 0 && model.BaseMat.Count == 0 &&
            model.MaterialHandlesPointer.Type == PointerType.Null &&
            model.MaterialPointers.All(pointer => pointer.Type == PointerType.Null) && model.Materials.Count == 0 && lods &&
            model.MaxLoadedLod == 0 && model.NumLods == 0 && model.CollLod == 0 && model.Flags == XModelFlags.None &&
            model.NumCollSurfs == 0 && model.Contents == 0 && model.CollSurfs.Count == 0 && model.BoneInfo.Count == 0 &&
            Zero(model.Radius) && Origin(model.Bounds.MidPoint) && Origin(model.Bounds.HalfSize) &&
            model.InvHighMipRadius.Count == 0 && model.MemUsage == 0 &&
            model.PhysPresetPointer.Type == PointerType.Null && model.PhysPreset is null &&
            model.PhysCollmapPointer.Type == PointerType.Null && model.PhysCollmap is null;
    }

    static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    static void Shape(XModelAsset model, int surfaces)
    {
        static void Size<T>(IReadOnlyList<T> values, int count, string name)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (count != values.Count)
                throw new InvalidDataException($"XModel.{name} requires exactly {count} values.");
        }
        int bones = model.NumBones, children = bones - model.NumRootBones;
        Check(children >= 0, "XModel.NumRootBones cannot exceed NumBones.");
        Check(model.NoScalePartBits.Count == 6, "XModel.NoScalePartBits requires exactly six words.");
        Check(model.Lods.Count == 4, "XModel requires exactly four serialized LOD rows.");
        Check(model.NumLods <= 4, "XModel.NumLods cannot exceed four.");
        Check(model.MaxLoadedLod is <= 3 or 255 && model.CollLod is <= 3 or 255,
            "XModel LOD indices must address one of four slots or use the 0xFF sentinel.");
        Size(model.BoneNames, bones, "BoneNames");
        Size(model.ParentList, children, "ParentList");
        Size(model.Quats, checked(children * 4), "Quats");
        Size(model.Trans, checked(children * 3), "Trans");
        Size(model.PartClassification, bones, "PartClassification");
        Size(model.BaseMat, bones, "BaseMat");
        Size(model.Materials, surfaces, "Materials");
        Check(model.MaterialPointers.Count == 0 || model.MaterialPointers.Count == surfaces,
            "XModel.MaterialPointers must be absent or match the serialized surface count.");
        Size(model.BoneInfo, bones, "BoneInfo");
        Size(model.InvHighMipRadius, surfaces, "InvHighMipRadius");
        Check(model.NumCollSurfs >= 0 && model.CollSurfs.Count == model.NumCollSurfs,
            "XModel.CollSurfs count must equal nonnegative NumCollSurfs.");
        Check(model.ParentList.All(parentIndex => parentIndex < bones), "XModel.ParentList contains an out-of-range bone index.");
    }

    static void Float(LinkTemplateWriter writer, float value, string path) =>
        writer.WriteSingle(float.IsFinite(value) ? value : throw new InvalidDataException($"{path} must be finite."));

    static void Vector(LinkTemplateWriter writer, Vec3 vector, string path)
    {
        Float(writer, vector.X, path + ".X");
        Float(writer, vector.Y, path + ".Y");
        Float(writer, vector.Z, path + ".Z");
    }

    static void Box(LinkTemplateWriter writer, Bounds bounds, string path)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        Vector(writer, bounds.MidPoint, path + ".MidPoint");
        Vector(writer, bounds.HalfSize, path + ".HalfSize");
    }

    private XModelLinkPlan(AssetKey key, string name, XModelAsset model, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        var retained = model.SerializedNumSurfs;
        byte surfaces = retained ?? model.NumSurfs;
        Shape(model, surfaces);
        var links = new List<(int Slot, string Path, LinkStorageTarget? Table, AssetDependency? Asset)>(16);
        void Asset(int at, AssetDependency? asset) => links.Add((at, "", null, asset));

        void Table(int at, string field, XPointerReference pointer, int align, byte[] data,
            Func<Func<LinkStorageSymbol,int,IEnumerable<LinkOperation>>>? prepare = null)
        {
            string path = "XModel." + field;
            if (data.Length == 0)
            {
                if (pointer.Type == PointerType.Null) return;
                throw new NotSupportedException($"{path} cannot preserve present-empty storage.");
            }
            if (pointer.Type is not (PointerType.Null or PointerType.Inline or PointerType.Offset))
                throw new NotSupportedException($"{path} uses unsupported source form {pointer.Type}.");
            var edits = prepare?.Invoke();
            const XFileBlockType block = XFileBlockType.LARGE;
            if (pointer.Type != PointerType.Offset)
            {
                links.Add((at, path, scope.FreezeStorage(pointer, data, block, align, edits, path), null));
                return;
            }
            var range = scope.FreezeStorageRange(pointer, data, block, align, edits, path);
            var view = range.View;
            // A partial range may be exported without the asset that owns its bytes.
            if (!range.CanMaterializeRoot || view.Addend != 0 ||
                view.Length != view.Storage.Definition.ByteLength || view.CompositeRange is not null)
                range = range with { StandaloneValue = LinkStorageSymbol.SourceBytes(block, data, align,
                    edits == null ? null : owner => edits(owner, 0)) };
            links.Add((at, path, range, null));
        }

        void Rows<T>(int at, string field, XPointerReference pointer, int stride, IReadOnlyList<T> rows,
            Action<LinkTemplateWriter,T,string> write)
        {
            var buffer = new LinkTemplateWriter(checked(rows.Count * stride));
            for (int i = 0; i < rows.Count; ++i)
            {
                string path = $"XModel.{field}[{i}]";
                if (rows[i] is not { } item) throw new InvalidDataException($"{path} cannot be null.");
                write(buffer, item, path);
            }
            Table(at, field, pointer, 4, buffer.Complete());
        }

        void Words<T>(int at, string field, XPointerReference pointer, IReadOnlyList<T> items, Func<T, ushort> encode)
        {
            var buffer = new LinkTemplateWriter(checked(items.Count * 2));
            foreach (var item in items) buffer.WriteUInt16(encode(item));
            Table(at, field, pointer, 2, buffer.Complete());
        }

        Table(0x24, "BoneNames", model.BoneNamesPointer.Untyped, 2, new byte[checked(model.BoneNames.Count * 2)], () =>
        {
            for (int i = 0; i < model.BoneNames.Count; i++)
                if (model.BoneNames[i] is null) throw new InvalidDataException($"XModel.BoneNames[{i}] cannot be null.");
            return (owner, start) => model.BoneNames.Select((bone, i) =>
                new ScriptStringLinkOperation(new LinkStorageCell(owner, checked(start + 2*i)), bone, $"XModel.BoneNames[{i}]"));
        });
        Table(0x28, "ParentList", model.ParentListPointer.Untyped, 1, model.ParentList.ToArray());
        Words(0x2c, "Quats", model.QuatsPointer.Untyped, model.Quats, value => unchecked((ushort)value));
        Rows(0x30, "Trans", model.TransPointer.Untyped, 4, model.Trans, Float);
        Table(0x34, "PartClassification", model.PartClassificationPointer.Untyped, 1, model.PartClassification.ToArray());
        Rows(0x38, "BaseMat", model.BaseMatPointer.Untyped, DObjAnimMat.SerializedSize, model.BaseMat, (writer,matrix,path) =>
        {
            Float(writer, matrix.Quat.X, path + ".Quat.X");
            Float(writer, matrix.Quat.Y, path + ".Quat.Y");
            Float(writer, matrix.Quat.Z, path + ".Quat.Z");
            Float(writer, matrix.Quat.W, path + ".Quat.W");
            Vector(writer, matrix.Trans, path + ".Trans");
            Float(writer, matrix.TransWeight, path + ".TransWeight");
        });
        Table(0x3c, "Materials", model.MaterialHandlesPointer.Untyped, 4, new byte[surfaces * 4], () =>
        {
            var deps = model.Materials.Select((material, i) => FreezeProviderDependency(
                model.MaterialPointers.Count > 0 ? model.MaterialPointers[i].Untyped : default,
                material, XAssetType.Material, $"XModel.Materials[{i}]")).ToArray();
            IEnumerable<LinkOperation> Providers(LinkStorageSymbol owner, int start)
            {
                for (int i = 0; i < deps.Length; ++i)
                    if (deps[i] is { } dependency)
                        yield return new ProviderLinkOperation(new LinkStorageCell(owner, checked(start + 4*i)), dependency);
            }
            return Providers;
        });

        var lods = new (float, ushort, ushort, uint[])[4];
        for (int i = 0; i < lods.Length; ++i)
        {
            string path = $"XModel.Lods[{i}]";
            var lod = model.Lods[i] ?? throw new InvalidDataException(path + " cannot be null.");
            NotSupportedException Missing(string part) =>
                new($"Imported XModel LOD {i} has no retained pre-canonical {part}.");
            bool imported = retained.HasValue;
            ushort count = imported ? lod.SerializedNumSurfs ?? throw Missing("NumSurfs") : lod.NumSurfs;
            ushort first = imported ? lod.SerializedSurfIndex ?? throw Missing("SurfIndex") : lod.SurfIndex;
            IReadOnlyList<uint> bits = imported ? lod.SerializedPartBits ?? throw Missing("PartBits") : lod.PartBits;
            Check(bits.Count == 6, path + ".PartBits requires six words.");
            Asset(checked(0x48 + XModelLodInfo.SerializedSize * i), FreezeProviderDependency(
                lod.ModelSurfsPointer.Untyped, lod.ModelSurfs, XAssetType.XModelSurfs, path + ".ModelSurfs"));
            if (lod.ModelSurfs is { } mesh && (mesh.Surfaces.Count != 0 || mesh.SurfsPointer.Type != PointerType.Null)
                && mesh.Surfaces.Count != count)
                throw new NotSupportedException(path + " wire surface count does not equal its retained XModelSurfs rows.");
            lods[i] = (lod.Dist, count, first, bits.ToArray());
        }

        Rows(0xe4, "CollSurfs", model.CollSurfsPointer.Untyped, XModelCollSurf.SerializedSize, model.CollSurfs, (writer,surface,path) =>
        {
            Check(surface.BoneIndex >= 0 && surface.BoneIndex < model.NumBones, path + ".BoneIndex is out of range.");
            Box(writer, surface.Bounds, path + ".Bounds");
            writer.WriteInt32(surface.BoneIndex);
            writer.WriteInt32((int)surface.Contents);
            writer.WriteInt32((int)surface.SurfaceFlags);
        });
        Rows(0xf0, "BoneInfo", model.BoneInfoPointer.Untyped, XBoneInfo.SerializedSize, model.BoneInfo, (writer,bone,path) =>
        {
            Box(writer, bone.Bounds, path + ".Bounds");
            Float(writer, bone.RadiusSquared, path + ".RadiusSquared");
        });
        Words(0x110, "InvHighMipRadius", model.InvHighMipRadiusPointer.Untyped, model.InvHighMipRadius, value => value);
        Asset(0x118, FreezeProviderDependency(model.PhysPresetPointer.Untyped, model.PhysPreset,
            XAssetType.PhysPreset, "XModel.PhysPreset"));
        Asset(0x11c, FreezeProviderDependency(model.PhysCollmapPointer.Untyped, model.PhysCollmap,
            XAssetType.PhysCollmap, "XModel.PhysCollmap"));
        LinkStorageSymbol? pairs = surfaces > 0 ? LinkStorageSymbol.SourceFree(XFileBlockType.VERTEX,
            checked(4 * surfaces), 4, LinkMaterializationKind.VertexReservation) : null;

        var root = new LinkTemplateWriter(XModelAsset.SerializedSize);
        root.Skip(4);
        root.WriteBytes([model.NumBones, model.NumRootBones, surfaces, (byte)model.LodRampType]);
        Float(root, model.Scale, "XModel.Scale");
        foreach (var word in model.NoScalePartBits) root.WriteUInt32(word);
        root.Skip(28);
        foreach (var (dist,count,first,bits) in lods)
        {
            Float(root, dist, "XModel.Lod.Dist");
            root.WriteUInt16(count);
            root.WriteUInt16(first);
            root.Skip(4);
            foreach (var word in bits) root.WriteUInt32(word);
            root.WriteInt32(0);
        }
        root.WriteBytes([model.MaxLoadedLod, model.NumLods, model.CollLod, (byte)model.Flags]);
        root.Skip(4);
        root.WriteInt32(model.NumCollSurfs);
        root.WriteInt32(model.Contents);
        root.Skip(4);
        Float(root, model.Radius, "XModel.Radius");
        Box(root, model.Bounds, "XModel.Bounds");
        root.Skip(4);
        root.WriteInt32(model.MemUsage);
        root.Skip(8);
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, root.Complete(), 4, Fixups);

        IEnumerable<LinkOperation> Fixups(LinkStorageSymbol owner)
        {
            if (pairs != null) yield return new MaterializeStorageLinkOperation(pairs, "XModel.RuntimeSurfacePairs");
            yield return NameOperation(owner, 0);
            foreach (var (at,path,table,asset) in links)
            {
                if (asset is { } dependency) yield return ProviderOperation(owner, at, dependency);
                if (table is { } target) yield return new DirectStorageLinkOperation(
                    new LinkStorageCell(owner, at), target.View, target.CanMaterializeRoot, path, target.StandaloneValue);
            }
        }
    }
}
