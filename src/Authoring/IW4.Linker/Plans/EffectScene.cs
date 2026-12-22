using IW4.Game.Assets;
using IW4.Game.Assets.FxMap;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using static IW4.Linker.Plans.MapEntsPlanStorage;

namespace IW4.Linker.Plans;

// Glass definitions and initial states consume source bytes. Mutable working
// arrays are source-free RUNTIME allocations in the PS3 loader.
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

    static byte[] Header(FxGlassSystem glass)
    {
        var writer = new LinkTemplateWriter(FxWorldAsset.SerializedSize);
        writer.Skip(4);
        writer.WriteInt32(glass.Time);
        writer.WriteInt32(glass.PrevTime);
        writer.WriteUInt32(glass.DefCount);
        writer.WriteUInt32(glass.PieceLimit);
        writer.WriteUInt32(glass.PieceWordCount);
        writer.WriteUInt32(glass.InitPieceCount);
        writer.WriteUInt32(glass.CellCount);
        writer.WriteUInt32(glass.ActivePieceCount);
        writer.WriteUInt32(glass.FirstFreePiece);
        writer.WriteUInt32(glass.GeoDataLimit);
        writer.WriteUInt32(glass.GeoDataCount);
        writer.WriteUInt32(glass.InitGeoDataCount);
        writer.Skip(Fields.Length * 4);
        writer.WriteByte(glass.NeedToCompactData);
        writer.WriteByte(glass.InitCount);
        writer.WriteUInt16(glass.Pad66);
        writer.WriteSingle(glass.EffectChanceAccum);
        writer.WriteInt32(glass.LastPieceDeletionTime);
        return writer.Complete();
    }

    static InvalidDataException Error(string text) => new(Path + text);

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        FxWorldAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        var glass = definition.GlassSystem ?? throw new InvalidDataException("FxMap.GlassSystem cannot be null.");
        int?[] counts = [glass.Defs?.Count, glass.PiecePlaces?.Count, glass.PieceStates?.Count, glass.PieceDynamics?.Count,
            glass.GeoData?.Count, glass.IsInUse?.Count, glass.CellBits?.Count, glass.VisData?.Count, glass.LinkOrg?.Count,
            glass.HalfThickness?.Count, glass.LightingHandles?.Count, glass.InitPieceStates?.Count, glass.InitGeoData?.Count];
        if (originalSerializedName.StartsWith(','))
        {
            if (BitConverter.SingleToInt32Bits(glass.EffectChanceAccum) != 0 || Header(glass).Any(value => value != 0) ||
                glass.DefsPointer.Raw != 0 || glass.PiecePlacesPointer.Raw != 0 ||
                glass.PieceStatesPointer.Raw != 0 || glass.PieceDynamicsPointer.Raw != 0 || glass.GeoDataPointer.Raw != 0 ||
                glass.IsInUsePointer.Raw != 0 || glass.CellBitsPointer.Raw != 0 || glass.VisDataPointer.Raw != 0 ||
                glass.LinkOrgPointer.Raw != 0 || glass.HalfThicknessPointer.Raw != 0 || glass.LightingHandlesPointer.Raw != 0 ||
                glass.InitPieceStatesPointer.Raw != 0 || glass.InitGeoDataPointer.Raw != 0 ||
                counts.Any(count => (count ?? throw new NullReferenceException()) != 0))
                throw new InvalidDataException("A comma-prefixed FxMap provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.FxMap, originalSerializedName, freeze);
        }

        int[] sizes = CheckCounts(glass, counts);
        CheckRuntime(glass);
        var links = new List<Link>(Fields.Length);
        void Reserve(int slot, XPointerReference pointer, int stride = 4, int alignment = 4)
        {
            var length = sizes[slot];
            if (length == 0 && pointer.Type == PointerType.Null) return;
            if (pointer.CellAddress is not null && pointer.Type is not (PointerType.Insert or PointerType.Inline))
                throw Error(Fields[slot] + (pointer.Type == PointerType.Null
                    ? " retains a captured null pointer with non-empty semantic storage."
                    : $" retains an unsupported captured {pointer.Type} pointer."));
            var symbol = LinkStorageSymbol.SourceFree(XFileBlockType.RUNTIME, checked(length * stride),
                alignment, LinkMaterializationKind.RuntimeZeroFill);
            links.Add(new(slot, null, symbol));
        }

        void Table(int slot, XPointerReference pointer, int stride, Action<LinkTemplateWriter,int> write,
            Func<LinkStorageSymbol, int, IEnumerable<LinkOperation>>? relocate = null)
        {
            int count = sizes[slot];
            if (count == 0 && pointer.Type == PointerType.Null) return;
            var path = Path + Fields[slot];
            var writer = new LinkTemplateWriter(checked(stride * count));
            for (int i = 0; i < count; ++i) write(writer, i);
            var storage = freeze.FreezeStorage(pointer, writer.Complete(), XFileBlockType.LARGE,
                slot == 10 ? 2 : 4, relocate, path);
            links.Add(new(slot, storage, null));
        }

        var deps = new List<(int Offset, AssetDependency Dependency)>();
        Table(0, glass.DefsPointer.Untyped, FxGlassDef.SerializedSize,
            (writer, i) => Definition(writer, glass.Defs![i], i, deps),
            (table, start) => deps.Select(dependency => ProviderOperation(table, checked(start + dependency.Offset), dependency.Dependency)));

        Reserve(1, glass.PiecePlacesPointer.Untyped, FxGlassPiecePlace.SerializedSize);
        Reserve(2, glass.PieceStatesPointer.Untyped, FxGlassPieceState.SerializedSize);
        Reserve(3, glass.PieceDynamicsPointer.Untyped, FxGlassPieceDynamics.SerializedSize);
        Reserve(4, glass.GeoDataPointer.Untyped, FxGlassGeometryData.SerializedSize);
        Reserve(5, glass.IsInUsePointer.Untyped);
        Reserve(6, glass.CellBitsPointer.Untyped);
        Reserve(7, glass.VisDataPointer.Untyped, 1, 16);
        Reserve(8, glass.LinkOrgPointer.Untyped, 12);
        Reserve(9, glass.HalfThicknessPointer.Untyped, 4, 16);
        Table(10, glass.LightingHandlesPointer.Untyped, 2, (writer, i) => writer.WriteUInt16(glass.LightingHandles![i]));
        Table(11, glass.InitPieceStatesPointer.Untyped, FxGlassInitPieceState.SerializedSize,
            (writer, i) => Initial(writer, glass.InitPieceStates![i] ?? throw Error($"InitPieceStates[{i}] cannot be null.")));
        Table(12, glass.InitGeoDataPointer.Untyped, FxGlassGeometryData.SerializedSize,
            (writer, i) => writer.WriteUInt32(glass.InitGeoData![i].PackedValue));
        return new FxWorldLinkPlan(key, originalSerializedName, freeze, Header(glass), links);
    }

    static void Definition(LinkTemplateWriter writer, FxGlassDef definition, int i, List<(int,AssetDependency)> refs)
    {
        var name = Path + $"Defs[{i}]";
        if (definition == null) throw new InvalidDataException(name + " cannot be null.");
        var uv = definition.TexVecs ?? throw new InvalidDataException(name + ".TexVecs cannot be null.");
        if (uv.Count != 2) throw new InvalidDataException(name + ".TexVecs requires exactly two rows.");

        void Bind(int offset, AssetDependency? dependency)
        {
            if (dependency is {} dep) refs.Add((checked(i * FxGlassDef.SerializedSize + offset), dep));
        }
        Bind(32, FreezeProviderDependency(definition.PhysPresetPointer.Untyped, definition.PhysPreset,
            XAssetType.PhysPreset, name + ".PhysPreset"));
        Bind(24, FreezeProviderDependency(definition.MaterialPointer.Untyped, definition.Material,
            XAssetType.Material, name + ".Material"));
        Bind(28, FreezeProviderDependency(definition.MaterialShatteredPointer.Untyped, definition.MaterialShattered,
            XAssetType.Material, name + ".MaterialShattered"));
        WriteFloats(writer, definition.HalfThickness, uv[0].X, uv[0].Y, uv[1].X, uv[1].Y);
        writer.WriteUInt32(definition.Color);
        writer.Skip(12);
        WriteFloats(writer, definition.InvHighMipRadius, definition.ShatteredInvHighMipRadius);
    }

    static void Initial(LinkTemplateWriter writer, FxGlassInitPieceState state)
    {
        var rotation = state.Frame.Quat;
        WriteFloats(writer, rotation.X, rotation.Y, rotation.Z, rotation.W);
        WriteVec3(writer, state.Frame.Origin);
        WriteFloats(writer, state.Radius, state.TexCoordOrigin.X, state.TexCoordOrigin.Y);
        writer.WriteUInt32(state.SupportMask);
        writer.WriteSingle(state.AreaX2);
        writer.WriteByte(state.DefIndex);
        writer.WriteByte(state.VertCount);
        writer.WriteByte(state.FanDataCount);
        writer.WriteByte(state.Pad33);
    }

    static int[] CheckCounts(FxGlassSystem glass, int?[] counts)
    {
        for (int i = 0; i < counts.Length; ++i)
            if (!counts[i].HasValue) throw Error(Fields[i] + " cannot be null.");

        static int Size(uint count, string name) =>
            count <= int.MaxValue ? (int)count : throw Error(name + " exceeds Int32.");
        var defs = Size(glass.DefCount, "DefCount");
        var limit = Size(glass.PieceLimit, "PieceLimit");
        var words = Size(glass.PieceWordCount, "PieceWordCount");
        var initial = Size(glass.InitPieceCount, "InitPieceCount");
        var cells = Size(glass.CellCount, "CellCount");
        var geo = Size(glass.GeoDataLimit, "GeoDataLimit");
        var initGeo = Size(glass.InitGeoDataCount, "InitGeoDataCount");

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
        if (glass.GeoDataCount > glass.GeoDataLimit) throw Error("GeoDataCount cannot exceed GeoDataLimit.");
        if (glass.ActivePieceCount > glass.PieceLimit) throw Error("ActivePieceCount cannot exceed PieceLimit.");
        return sizes;
    }

    static void CheckRuntime(FxGlassSystem glass)
    {
        static bool Nonzero(float value) => BitConverter.SingleToInt32Bits(value) != 0;
        static bool Vector(Vec3 vector) => Nonzero(vector.X) || Nonzero(vector.Y) || Nonzero(vector.Z);
        static void Check<T>(int slot, IReadOnlyList<T> rows, Func<T,int,bool> used)
        {
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (slot <= 3 && row is null) throw Error($"{Fields[slot]}[{i}] cannot be null.");
                if (used(row, i)) throw Error(Fields[slot] + " is RUNTIME storage and must be bitwise zero-filled.");
            }
        }
        Check(1, glass.PiecePlaces, (placement, _) =>
        {
            var rotation = placement.Frame.Quat;
            return Nonzero(rotation.X) || Nonzero(rotation.Y) || Nonzero(rotation.Z) || Nonzero(rotation.W) ||
                Vector(placement.Frame.Origin) || Nonzero(placement.Radius) || placement.NextFree != 0;
        });
        Check(2, glass.PieceStates, (state, i) =>
        {
            var pad = state.Pad11 ?? throw Error($"PieceStates[{i}].Pad11 cannot be null.");
            return pad.Count != 5 || pad.Any(value => value != 0) || Nonzero(state.TexCoordOrigin.X) ||
                Nonzero(state.TexCoordOrigin.Y) || state.SupportMask != 0 || state.InitIndex != 0 ||
                state.GeoDataStart != 0 || state.DefIndex != 0 || state.VertCount != 0 || state.HoleDataCount != 0 ||
                state.CrackDataCount != 0 || state.FanDataCount != 0 || state.Flags != 0 || Nonzero(state.AreaX2);
        });
        Check(3, glass.PieceDynamics, (dynamics, _) => dynamics.FallTime != 0 || dynamics.PhysObjId != 0 ||
            dynamics.PhysJointId != 0 || Vector(dynamics.Vel) || Vector(dynamics.AVel));
        Check(4, glass.GeoData, (geometry, _) => geometry.PackedValue != 0);
        Check(5, glass.IsInUse, (word, _) => word != 0);
        Check(6, glass.CellBits, (bits, _) => bits != 0);
        Check(7, glass.VisData, (visibility, _) => visibility != 0);
        Check(8, glass.LinkOrg, (origin, _) => Vector(origin));
        Check(9, glass.HalfThickness, (thickness, _) => Nonzero(thickness));
    }
}
