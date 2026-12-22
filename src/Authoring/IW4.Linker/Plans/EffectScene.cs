using IW4.Game.Assets;
using IW4.Game.Assets.FxMap;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using static IW4.Linker.Plans.MapEntsPlanStorage;

namespace IW4.Linker.Plans;

internal sealed class FxWorldLinkPlan : AssetLinkPlan
{
    const string Path = "FxMap.GlassSystem.";
    // Slots correspond to the consecutive pointers at byte 0x34 of the FxMap root.
    static readonly string[] Fields = ["Defs", "PiecePlaces", "PieceStates", "PieceDynamics",
        "GeoData", "IsInUse", "CellBits", "VisData", "LinkOrg", "HalfThickness",
        "LightingHandles", "InitPieceStates", "InitGeoData"];

    internal override LinkStorageSymbol Root { get; }

    readonly record struct Link(int Slot, LinkStorageTarget? Source, LinkStorageSymbol? Runtime);

    FxWorldLinkPlan(AssetKey key, string name, LinkAssetFreezeScope scope, byte[] bytes, List<Link> links)
        : base(key, name, scope.FreezeProviderName(name, 0, "Asset.Name"))
    {
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, bytes, 4, owner =>
        {
            List<LinkOperation> ops = [NameOperation(owner, 0)];
            foreach (var (slot, source, runtime) in links)
            {
                var offset = 0x34 + 4 * slot;
                var path = Path + Fields[slot];
                if (source is {} target) ops.Add(DirectOperation(owner, offset, target, path));
                else ops.Add(PresenceOperation(owner, offset, runtime!, path));
            }
            return ops;
        });
    }

    static byte[] Header(FxGlassSystem g)
    {
        var w = new LinkTemplateWriter(FxWorldAsset.SerializedSize);
        w.Skip(4);
        w.WriteInt32(g.Time);
        w.WriteInt32(g.PrevTime);
        w.WriteUInt32(g.DefCount);
        w.WriteUInt32(g.PieceLimit);
        w.WriteUInt32(g.PieceWordCount);
        w.WriteUInt32(g.InitPieceCount);
        w.WriteUInt32(g.CellCount);
        w.WriteUInt32(g.ActivePieceCount);
        w.WriteUInt32(g.FirstFreePiece);
        w.WriteUInt32(g.GeoDataLimit);
        w.WriteUInt32(g.GeoDataCount);
        w.WriteUInt32(g.InitGeoDataCount);
        w.Skip(Fields.Length * 4);
        w.WriteByte(g.NeedToCompactData);
        w.WriteByte(g.InitCount);
        w.WriteUInt16(g.Pad66);
        w.WriteSingle(g.EffectChanceAccum);
        w.WriteInt32(g.LastPieceDeletionTime);
        return w.Complete();
    }

    static InvalidDataException Error(string text) => new(Path + text);

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        FxWorldAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        var g = definition.GlassSystem ?? throw new InvalidDataException("FxMap.GlassSystem cannot be null.");
        int?[] counts = [g.Defs?.Count, g.PiecePlaces?.Count, g.PieceStates?.Count, g.PieceDynamics?.Count,
            g.GeoData?.Count, g.IsInUse?.Count, g.CellBits?.Count, g.VisData?.Count, g.LinkOrg?.Count,
            g.HalfThickness?.Count, g.LightingHandles?.Count, g.InitPieceStates?.Count, g.InitGeoData?.Count];
        if (originalSerializedName.StartsWith(','))
        {
            if (BitConverter.SingleToInt32Bits(g.EffectChanceAccum) != 0 || Header(g).Any(b => b != 0) ||
                g.DefsPointer.Raw != 0 || g.PiecePlacesPointer.Raw != 0 ||
                g.PieceStatesPointer.Raw != 0 || g.PieceDynamicsPointer.Raw != 0 || g.GeoDataPointer.Raw != 0 ||
                g.IsInUsePointer.Raw != 0 || g.CellBitsPointer.Raw != 0 || g.VisDataPointer.Raw != 0 ||
                g.LinkOrgPointer.Raw != 0 || g.HalfThicknessPointer.Raw != 0 || g.LightingHandlesPointer.Raw != 0 ||
                g.InitPieceStatesPointer.Raw != 0 || g.InitGeoDataPointer.Raw != 0 ||
                counts.Any(n => (n ?? throw new NullReferenceException()) != 0))
                throw new InvalidDataException("A comma-prefixed FxMap provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.FxMap, originalSerializedName, freeze);
        }

        int[] sizes = CheckCounts(g, counts);
        CheckRuntime(g);
        var links = new List<Link>(Fields.Length);
        void Reserve(int slot, XPointerReference p, int stride = 4, int alignment = 4)
        {
            var length = sizes[slot];
            if (length == 0 && p.Type == PointerType.Null) return;
            if (p.CellAddress is not null && p.Type is not (PointerType.Insert or PointerType.Inline))
                throw Error(Fields[slot] + (p.Type == PointerType.Null
                    ? " retains a captured null pointer with non-empty semantic storage."
                    : $" retains an unsupported captured {p.Type} pointer."));
            var symbol = LinkStorageSymbol.SourceFree(XFileBlockType.RUNTIME, checked(length * stride),
                alignment, LinkMaterializationKind.RuntimeZeroFill);
            links.Add(new(slot, null, symbol));
        }

        void Table(int slot, XPointerReference p, int stride, Action<LinkTemplateWriter,int> write,
            Func<LinkStorageSymbol, int, IEnumerable<LinkOperation>>? relocate = null)
        {
            int n = sizes[slot];
            if (n == 0 && p.Type == PointerType.Null) return;
            var path = Path + Fields[slot];
            var w = new LinkTemplateWriter(checked(stride * n));
            for (int i = 0; i < n; ++i) write(w, i);
            var storage = freeze.FreezeStorage(p, w.Complete(), XFileBlockType.LARGE,
                slot == 10 ? 2 : 4, relocate, path);
            links.Add(new(slot, storage, null));
        }

        var deps = new List<(int Offset, AssetDependency Dependency)>();
        Table(0, g.DefsPointer.Untyped, FxGlassDef.SerializedSize,
            (w, i) => Definition(w, g.Defs![i], i, deps),
            (table, start) => deps.Select(d => ProviderOperation(table, checked(start + d.Offset), d.Dependency)));

        Reserve(1, g.PiecePlacesPointer.Untyped, FxGlassPiecePlace.SerializedSize);
        Reserve(2, g.PieceStatesPointer.Untyped, FxGlassPieceState.SerializedSize);
        Reserve(3, g.PieceDynamicsPointer.Untyped, FxGlassPieceDynamics.SerializedSize);
        Reserve(4, g.GeoDataPointer.Untyped, FxGlassGeometryData.SerializedSize);
        Reserve(5, g.IsInUsePointer.Untyped);
        Reserve(6, g.CellBitsPointer.Untyped);
        Reserve(7, g.VisDataPointer.Untyped, 1, 16);
        Reserve(8, g.LinkOrgPointer.Untyped, 12);
        Reserve(9, g.HalfThicknessPointer.Untyped, 4, 16);
        Table(10, g.LightingHandlesPointer.Untyped, 2, (w, i) => w.WriteUInt16(g.LightingHandles![i]));
        Table(11, g.InitPieceStatesPointer.Untyped, FxGlassInitPieceState.SerializedSize,
            (w, i) => Initial(w, g.InitPieceStates![i] ?? throw Error($"InitPieceStates[{i}] cannot be null.")));
        Table(12, g.InitGeoDataPointer.Untyped, FxGlassGeometryData.SerializedSize,
            (w, i) => w.WriteUInt32(g.InitGeoData![i].PackedValue));
        return new FxWorldLinkPlan(key, originalSerializedName, freeze, Header(g), links);
    }

    static void Definition(LinkTemplateWriter w, FxGlassDef d, int i, List<(int,AssetDependency)> refs)
    {
        var name = Path + $"Defs[{i}]";
        if (d == null) throw new InvalidDataException(name + " cannot be null.");
        var uv = d.TexVecs ?? throw new InvalidDataException(name + ".TexVecs cannot be null.");
        if (uv.Count != 2) throw new InvalidDataException(name + ".TexVecs requires exactly two rows.");

        void Bind(int offset, AssetDependency? dependency)
        {
            if (dependency is {} dep) refs.Add((checked(i * FxGlassDef.SerializedSize + offset), dep));
        }
        Bind(32, FreezeProviderDependency(d.PhysPresetPointer.Untyped, d.PhysPreset,
            XAssetType.PhysPreset, name + ".PhysPreset"));
        Bind(24, FreezeProviderDependency(d.MaterialPointer.Untyped, d.Material,
            XAssetType.Material, name + ".Material"));
        Bind(28, FreezeProviderDependency(d.MaterialShatteredPointer.Untyped, d.MaterialShattered,
            XAssetType.Material, name + ".MaterialShattered"));
        WriteFloats(w, d.HalfThickness, uv[0].X, uv[0].Y, uv[1].X, uv[1].Y);
        w.WriteUInt32(d.Color);
        w.Skip(12);
        WriteFloats(w, d.InvHighMipRadius, d.ShatteredInvHighMipRadius);
    }

    static void Initial(LinkTemplateWriter w, FxGlassInitPieceState v)
    {
        var q = v.Frame.Quat;
        WriteFloats(w, q.X, q.Y, q.Z, q.W);
        WriteVec3(w, v.Frame.Origin);
        WriteFloats(w, v.Radius, v.TexCoordOrigin.X, v.TexCoordOrigin.Y);
        w.WriteUInt32(v.SupportMask);
        w.WriteSingle(v.AreaX2);
        w.WriteByte(v.DefIndex);
        w.WriteByte(v.VertCount);
        w.WriteByte(v.FanDataCount);
        w.WriteByte(v.Pad33);
    }

    static int[] CheckCounts(FxGlassSystem g, int?[] counts)
    {
        for (int i = 0; i < counts.Length; ++i)
            if (!counts[i].HasValue) throw Error(Fields[i] + " cannot be null.");

        static int Size(uint n, string name) =>
            n <= int.MaxValue ? (int)n : throw Error(name + " exceeds Int32.");
        var defs = Size(g.DefCount, "DefCount");
        var limit = Size(g.PieceLimit, "PieceLimit");
        var words = Size(g.PieceWordCount, "PieceWordCount");
        var initial = Size(g.InitPieceCount, "InitPieceCount");
        var cells = Size(g.CellCount, "CellCount");
        var geo = Size(g.GeoDataLimit, "GeoDataLimit");
        var initGeo = Size(g.InitGeoDataCount, "InitGeoDataCount");

        int bits, vis, thickness;
        var field = "CellBits count";
        try
        {
            checked
            {
                bits = words * cells;
                field = "VisData aligned count";
                vis = (limit + 16 - 1) & ~15;
                field = "HalfThickness aligned count";
                thickness = (limit + 4 - 1) & ~3;
            }
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException(Path + field + " exceeds Int32.", ex);
        }

        int[] sizes = [defs, limit, limit, limit, geo, words, bits, vis, limit, thickness, initial, initial, initGeo];
        for (int i = 0; i < sizes.Length; ++i)
            if (counts[i] != sizes[i])
                throw Error($"{Fields[i]} contains {counts[i]} row(s), but its native count requires {sizes[i]}.");
        if (g.GeoDataCount > g.GeoDataLimit) throw Error("GeoDataCount cannot exceed GeoDataLimit.");
        if (g.ActivePieceCount > g.PieceLimit) throw Error("ActivePieceCount cannot exceed PieceLimit.");
        return sizes;
    }

    static void CheckRuntime(FxGlassSystem g)
    {
        static bool Nonzero(float x) => BitConverter.SingleToInt32Bits(x) != 0;
        static bool Vector(Vec3 v) => Nonzero(v.X) || Nonzero(v.Y) || Nonzero(v.Z);
        static void Check<T>(int slot, IReadOnlyList<T> rows, Func<T,int,bool> used)
        {
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (slot <= 3 && row is null) throw Error($"{Fields[slot]}[{i}] cannot be null.");
                if (used(row, i)) throw Error(Fields[slot] + " is RUNTIME storage and must be bitwise zero-filled.");
            }
        }
        Check(1, g.PiecePlaces, (p, _) =>
        {
            var q = p.Frame.Quat;
            return Nonzero(q.X) || Nonzero(q.Y) || Nonzero(q.Z) || Nonzero(q.W) ||
                Vector(p.Frame.Origin) || Nonzero(p.Radius) || p.NextFree != 0;
        });
        Check(2, g.PieceStates, (s, i) =>
        {
            var pad = s.Pad11 ?? throw Error($"PieceStates[{i}].Pad11 cannot be null.");
            return pad.Count != 5 || pad.Any(b => b != 0) || Nonzero(s.TexCoordOrigin.X) ||
                Nonzero(s.TexCoordOrigin.Y) || s.SupportMask != 0 || s.InitIndex != 0 ||
                s.GeoDataStart != 0 || s.DefIndex != 0 || s.VertCount != 0 || s.HoleDataCount != 0 ||
                s.CrackDataCount != 0 || s.FanDataCount != 0 || s.Flags != 0 || Nonzero(s.AreaX2);
        });
        Check(3, g.PieceDynamics, (d, _) => d.FallTime != 0 || d.PhysObjId != 0 ||
            d.PhysJointId != 0 || Vector(d.Vel) || Vector(d.AVel));
        Check(4, g.GeoData, (v, _) => v.PackedValue != 0);
        Check(5, g.IsInUse, (v, _) => v != 0);
        Check(6, g.CellBits, (v, _) => v != 0);
        Check(7, g.VisData, (v, _) => v != 0);
        Check(8, g.LinkOrg, (v, _) => Vector(v));
        Check(9, g.HalfThickness, (v, _) => Nonzero(v));
    }
}
