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
        IEnumerable<LinkOperation> Links(LinkStorageSymbol s)
        {
            yield return NameOperation(s, 0);
            if (image is { } target) yield return ProviderOperation(s, 4, target);
        }
    }
}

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

    static bool Empty(XModelAsset m)
    {
        static bool Zero(float f) => BitConverter.SingleToInt32Bits(f) == 0;
        static bool Origin(Vec3 v) => Zero(v.X) && Zero(v.Y) && Zero(v.Z);
        static bool Blank(IReadOnlyList<uint> bits) => bits.All(x => x == 0) && bits.Count is 0 or 6;
        bool lods = m.Lods.Count is 0 or 4 && m.Lods.All(l =>
            Zero(l.Dist) && l.NumSurfs == 0 && l.SurfIndex == 0 && Blank(l.PartBits) &&
            l.ModelSurfsPointer.Type == PointerType.Null && l.ModelSurfs is null);
        return m.NumBones == 0 && m.NumRootBones == 0 && m.NumSurfs == 0 &&
            m.LodRampType == XModelLodRampType.Rigid && Zero(m.Scale) && Blank(m.NoScalePartBits) &&
            m.BoneNames.Count == 0 && m.ParentList.Count == 0 && m.Quats.Count == 0 &&
            m.Trans.Count == 0 && m.PartClassification.Count == 0 && m.BaseMat.Count == 0 &&
            m.MaterialHandlesPointer.Type == PointerType.Null &&
            m.MaterialPointers.All(p => p.Type == PointerType.Null) && m.Materials.Count == 0 && lods &&
            m.MaxLoadedLod == 0 && m.NumLods == 0 && m.CollLod == 0 && m.Flags == XModelFlags.None &&
            m.NumCollSurfs == 0 && m.Contents == 0 && m.CollSurfs.Count == 0 && m.BoneInfo.Count == 0 &&
            Zero(m.Radius) && Origin(m.Bounds.MidPoint) && Origin(m.Bounds.HalfSize) &&
            m.InvHighMipRadius.Count == 0 && m.MemUsage == 0 &&
            m.PhysPresetPointer.Type == PointerType.Null && m.PhysPreset is null &&
            m.PhysCollmapPointer.Type == PointerType.Null && m.PhysCollmap is null;
    }

    static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    static void Shape(XModelAsset m, int surfaces)
    {
        static void Size<T>(IReadOnlyList<T> values, int count, string name)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (count != values.Count)
                throw new InvalidDataException($"XModel.{name} requires exactly {count} values.");
        }
        int bones = m.NumBones, children = bones - m.NumRootBones;
        Check(children >= 0, "XModel.NumRootBones cannot exceed NumBones.");
        Check(m.NoScalePartBits.Count == 6, "XModel.NoScalePartBits requires exactly six words.");
        Check(m.Lods.Count == 4, "XModel requires exactly four serialized LOD rows.");
        Check(m.NumLods <= 4, "XModel.NumLods cannot exceed four.");
        Check(m.MaxLoadedLod is <= 3 or 255 && m.CollLod is <= 3 or 255,
            "XModel LOD indices must address one of four slots or use the 0xFF sentinel.");
        Size(m.BoneNames, bones, "BoneNames");
        Size(m.ParentList, children, "ParentList");
        Size(m.Quats, checked(children * 4), "Quats");
        Size(m.Trans, checked(children * 3), "Trans");
        Size(m.PartClassification, bones, "PartClassification");
        Size(m.BaseMat, bones, "BaseMat");
        Size(m.Materials, surfaces, "Materials");
        Check(m.MaterialPointers.Count == 0 || m.MaterialPointers.Count == surfaces,
            "XModel.MaterialPointers must be absent or match the serialized surface count.");
        Size(m.BoneInfo, bones, "BoneInfo");
        Size(m.InvHighMipRadius, surfaces, "InvHighMipRadius");
        Check(m.NumCollSurfs >= 0 && m.CollSurfs.Count == m.NumCollSurfs,
            "XModel.CollSurfs count must equal nonnegative NumCollSurfs.");
        Check(m.ParentList.All(i => i < bones), "XModel.ParentList contains an out-of-range bone index.");
    }

    static void Float(LinkTemplateWriter w, float x, string path) =>
        w.WriteSingle(float.IsFinite(x) ? x : throw new InvalidDataException($"{path} must be finite."));

    static void Vector(LinkTemplateWriter w, Vec3 v, string path)
    {
        Float(w, v.X, path + ".X");
        Float(w, v.Y, path + ".Y");
        Float(w, v.Z, path + ".Z");
    }

    static void Box(LinkTemplateWriter w, Bounds bounds, string path)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        Vector(w, bounds.MidPoint, path + ".MidPoint");
        Vector(w, bounds.HalfSize, path + ".HalfSize");
    }

    private XModelLinkPlan(AssetKey key, string name, XModelAsset m, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        var retained = m.SerializedNumSurfs;
        byte surfaces = retained ?? m.NumSurfs;
        Shape(m, surfaces);
        var links = new List<(int Slot, string Path, LinkStorageTarget? Table, AssetDependency? Asset)>(16);
        void Asset(int at, AssetDependency? asset) => links.Add((at, "", null, asset));

        void Table(int at, string field, XPointerReference p, int align, byte[] data,
            Func<Func<LinkStorageSymbol,int,IEnumerable<LinkOperation>>>? prepare = null)
        {
            string path = "XModel." + field;
            if (data.Length == 0)
            {
                if (p.Type == PointerType.Null) return;
                throw new NotSupportedException($"{path} cannot preserve present-empty storage.");
            }
            if (p.Type is not (PointerType.Null or PointerType.Inline or PointerType.Offset))
                throw new NotSupportedException($"{path} uses unsupported source form {p.Type}.");
            var edits = prepare?.Invoke();
            const XFileBlockType block = XFileBlockType.LARGE;
            if (p.Type != PointerType.Offset)
            {
                links.Add((at, path, scope.FreezeStorage(p, data, block, align, edits, path), null));
                return;
            }
            var range = scope.FreezeStorageRange(p, data, block, align, edits, path);
            var view = range.View;
            // A partial range may be exported without the asset that owns its bytes.
            if (!range.CanMaterializeRoot || view.Addend != 0 ||
                view.Length != view.Storage.Definition.ByteLength || view.CompositeRange is not null)
                range = range with { StandaloneValue = LinkStorageSymbol.SourceBytes(block, data, align,
                    edits == null ? null : s => edits(s, 0)) };
            links.Add((at, path, range, null));
        }

        void Rows<T>(int at, string field, XPointerReference p, int stride, IReadOnlyList<T> rows,
            Action<LinkTemplateWriter,T,string> write)
        {
            var buffer = new LinkTemplateWriter(checked(rows.Count * stride));
            for (int i = 0; i < rows.Count; ++i)
            {
                string path = $"XModel.{field}[{i}]";
                if (rows[i] is not { } item) throw new InvalidDataException($"{path} cannot be null.");
                write(buffer, item, path);
            }
            Table(at, field, p, 4, buffer.Complete());
        }

        void Words<T>(int at, string field, XPointerReference p, IReadOnlyList<T> items, Func<T, ushort> encode)
        {
            var buffer = new LinkTemplateWriter(checked(items.Count * 2));
            foreach (var item in items) buffer.WriteUInt16(encode(item));
            Table(at, field, p, 2, buffer.Complete());
        }

        Table(0x24, "BoneNames", m.BoneNamesPointer.Untyped, 2, new byte[checked(m.BoneNames.Count * 2)], () =>
        {
            for (int i = 0; i < m.BoneNames.Count; i++)
                if (m.BoneNames[i] is null) throw new InvalidDataException($"XModel.BoneNames[{i}] cannot be null.");
            return (s, start) => m.BoneNames.Select((v,i) =>
                new ScriptStringLinkOperation(new LinkStorageCell(s, checked(start + 2*i)), v, $"XModel.BoneNames[{i}]"));
        });
        Table(0x28, "ParentList", m.ParentListPointer.Untyped, 1, m.ParentList.ToArray());
        Words(0x2c, "Quats", m.QuatsPointer.Untyped, m.Quats, v => unchecked((ushort)v));
        Rows(0x30, "Trans", m.TransPointer.Untyped, 4, m.Trans, Float);
        Table(0x34, "PartClassification", m.PartClassificationPointer.Untyped, 1, m.PartClassification.ToArray());
        Rows(0x38, "BaseMat", m.BaseMatPointer.Untyped, DObjAnimMat.SerializedSize, m.BaseMat, (w,v,p) =>
        {
            Float(w, v.Quat.X, p + ".Quat.X");
            Float(w, v.Quat.Y, p + ".Quat.Y");
            Float(w, v.Quat.Z, p + ".Quat.Z");
            Float(w, v.Quat.W, p + ".Quat.W");
            Vector(w, v.Trans, p + ".Trans");
            Float(w, v.TransWeight, p + ".TransWeight");
        });
        Table(0x3c, "Materials", m.MaterialHandlesPointer.Untyped, 4, new byte[surfaces * 4], () =>
        {
            var deps = m.Materials.Select((v,i) => FreezeProviderDependency(
                m.MaterialPointers.Count > 0 ? m.MaterialPointers[i].Untyped : default,
                v, XAssetType.Material, $"XModel.Materials[{i}]")).ToArray();
            IEnumerable<LinkOperation> Providers(LinkStorageSymbol s, int start)
            {
                for (int i = 0; i < deps.Length; ++i)
                    if (deps[i] is { } d)
                        yield return new ProviderLinkOperation(new LinkStorageCell(s, checked(start + 4*i)), d);
            }
            return Providers;
        });

        var lods = new (float, ushort, ushort, uint[])[4];
        for (int i = 0; i < lods.Length; ++i)
        {
            string path = $"XModel.Lods[{i}]";
            var l = m.Lods[i] ?? throw new InvalidDataException(path + " cannot be null.");
            NotSupportedException Missing(string part) =>
                new($"Imported XModel LOD {i} has no retained pre-canonical {part}.");
            bool imported = retained.HasValue;
            ushort count = imported ? l.SerializedNumSurfs ?? throw Missing("NumSurfs") : l.NumSurfs;
            ushort first = imported ? l.SerializedSurfIndex ?? throw Missing("SurfIndex") : l.SurfIndex;
            IReadOnlyList<uint> bits = imported ? l.SerializedPartBits ?? throw Missing("PartBits") : l.PartBits;
            Check(bits.Count == 6, path + ".PartBits requires six words.");
            Asset(checked(0x48 + XModelLodInfo.SerializedSize * i), FreezeProviderDependency(
                l.ModelSurfsPointer.Untyped, l.ModelSurfs, XAssetType.XModelSurfs, path + ".ModelSurfs"));
            if (l.ModelSurfs is { } mesh && (mesh.Surfaces.Count != 0 || mesh.SurfsPointer.Type != PointerType.Null)
                && mesh.Surfaces.Count != count)
                throw new NotSupportedException(path + " wire surface count does not equal its retained XModelSurfs rows.");
            lods[i] = (l.Dist, count, first, bits.ToArray());
        }

        Rows(0xe4, "CollSurfs", m.CollSurfsPointer.Untyped, XModelCollSurf.SerializedSize, m.CollSurfs, (w,v,p) =>
        {
            Check(v.BoneIndex >= 0 && v.BoneIndex < m.NumBones, p + ".BoneIndex is out of range.");
            Box(w, v.Bounds, p + ".Bounds");
            w.WriteInt32(v.BoneIndex);
            w.WriteInt32((int)v.Contents);
            w.WriteInt32((int)v.SurfaceFlags);
        });
        Rows(0xf0, "BoneInfo", m.BoneInfoPointer.Untyped, XBoneInfo.SerializedSize, m.BoneInfo, (w,v,p) =>
        {
            Box(w, v.Bounds, p + ".Bounds");
            Float(w, v.RadiusSquared, p + ".RadiusSquared");
        });
        Words(0x110, "InvHighMipRadius", m.InvHighMipRadiusPointer.Untyped, m.InvHighMipRadius, v => v);
        Asset(0x118, FreezeProviderDependency(m.PhysPresetPointer.Untyped, m.PhysPreset,
            XAssetType.PhysPreset, "XModel.PhysPreset"));
        Asset(0x11c, FreezeProviderDependency(m.PhysCollmapPointer.Untyped, m.PhysCollmap,
            XAssetType.PhysCollmap, "XModel.PhysCollmap"));
        LinkStorageSymbol? pairs = surfaces > 0 ? LinkStorageSymbol.SourceFree(XFileBlockType.VERTEX,
            checked(4 * surfaces), 4, LinkMaterializationKind.VertexReservation) : null;

        var root = new LinkTemplateWriter(XModelAsset.SerializedSize);
        root.Skip(4);
        root.WriteBytes([m.NumBones, m.NumRootBones, surfaces, (byte)m.LodRampType]);
        Float(root, m.Scale, "XModel.Scale");
        foreach (var word in m.NoScalePartBits) root.WriteUInt32(word);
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
        root.WriteBytes([m.MaxLoadedLod, m.NumLods, m.CollLod, (byte)m.Flags]);
        root.Skip(4);
        root.WriteInt32(m.NumCollSurfs);
        root.WriteInt32(m.Contents);
        root.Skip(4);
        Float(root, m.Radius, "XModel.Radius");
        Box(root, m.Bounds, "XModel.Bounds");
        root.Skip(4);
        root.WriteInt32(m.MemUsage);
        root.Skip(8);
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, root.Complete(), 4, Fixups);

        IEnumerable<LinkOperation> Fixups(LinkStorageSymbol owner)
        {
            if (pairs != null) yield return new MaterializeStorageLinkOperation(pairs, "XModel.RuntimeSurfacePairs");
            yield return NameOperation(owner, 0);
            foreach (var (at,path,table,asset) in links)
            {
                if (asset is { } a) yield return ProviderOperation(owner, at, a);
                if (table is { } t) yield return new DirectStorageLinkOperation(
                    new LinkStorageCell(owner, at), t.View, t.CanMaterializeRoot, path, t.StandaloneValue);
            }
        }
    }
}
