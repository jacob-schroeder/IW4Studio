using IW4.Game.Assets.FxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.IO;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Assets.Physics;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using static IW4.Loaders.Assets.MapInput;

namespace IW4.Loaders.Assets.FxMap;

public sealed class FxWorldLoader() : XAssetLoader<FxWorldAsset>(XAssetType.FxMap, FxWorldAsset.SerializedSize, "FxWorld")
{
    readonly MaterialLoader surfaces = new();
    readonly PhysPresetLoader physics = new();
    protected override bool ValidatePackedPointerRange => false;

    static int Length(uint value, string name) => value <= int.MaxValue ? (int)value :
        throw new InvalidDataException($"{name} {value} exceeds supported managed count range.");

    static int Round(int n, int unit) => checked((n + unit - 1) & -unit);

    static int Position(FastFileCursor data, string name) =>
        data.AddressAt(data.Offset)?.Offset ??
        throw new InvalidDataException($"{name} cursor has no destination block address.");

    protected override FxWorldAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        int offset = cursor.Offset;
        var map = new MapInput(cursor, context);
        var h = map.Root(expectedRootAddress, SerializedSize, AssetName);
        var name = map.Direct<string>(h);
        int start = h.Offset;
        int address = Position(h, nameof(FxGlassSystem));
        int time = h.ReadInt32(), prev = h.ReadInt32();
        uint definitions = h.ReadUInt32(), limit = h.ReadUInt32(), words = h.ReadUInt32(),
            initial = h.ReadUInt32(), cells = h.ReadUInt32(), active = h.ReadUInt32(),
            free = h.ReadUInt32(), capacity = h.ReadUInt32(), used = h.ReadUInt32(), initialGeo = h.ReadUInt32();

        XPointer<T[]> ArrayPointer<T>() => map.Direct<T[]>(h);
        var defs = ArrayPointer<FxGlassDef>();
        var places = ArrayPointer<FxGlassPiecePlace>();
        var states = ArrayPointer<FxGlassPieceState>();
        var dynamics = ArrayPointer<FxGlassPieceDynamics>();
        var geo = ArrayPointer<FxGlassGeometryData>();
        var inUse = ArrayPointer<uint>();
        var bits = ArrayPointer<uint>();
        var vis = ArrayPointer<byte>();
        var origins = ArrayPointer<Vec3>();
        var thickness = ArrayPointer<float>();
        var lights = ArrayPointer<ushort>();
        var initStates = ArrayPointer<FxGlassInitPieceState>();
        var initGeo = ArrayPointer<FxGlassGeometryData>();
        byte compact = h.ReadByte(), init = h.ReadByte();
        var pad = h.ReadUInt16();
        var chance = h.ReadSingle();
        var last = h.ReadInt32();
        Size(nameof(FxGlassSystem), h.Offset - start, FxGlassSystem.SerializedSize);
        Size(AssetName, h.Offset, SerializedSize);

        using var block = map.Enter();
        var title = map.Text(name);

        byte[] Load(XPointerReference p, int n, int width, int alignment, string field,
            out XBlockAddress target, bool definition = false)
        {
            string key = "FxGlassSystem." + field;
            int length;
            switch (p.Type)
            {
                case PointerType.Null:
                    RequireEmpty(key, n);
                    if (!definition)
                    {
                        target = default;
                        return [];
                    }
                    target = context.Blocks.CurrentAddress;
                    length = 0;
                    break;
                case PointerType.Insert:
                case PointerType.Inline:
                    length = definition ? 0 : checked(width * n);
                    target = context.PointerReader.PatchInlinePointerCell(p, alignment);
                    if (definition)
                        length = checked(width * n);
                    break;
                case PointerType.Offset:
                    throw new InvalidDataException($"{key} pointer 0x{p.Raw:X8} is packed, but PS3 Load_FxGlassSystem only proves null/non-null inline array loading.");
                default:
                    throw new InvalidDataException($"{key} pointer 0x{p.Raw:X8} is not inline/insert/null.");
            }
            var data = context.Blocks.Load(cursor, length, out var actual);
            if (target != actual)
                throw new InvalidDataException($"{key} pointer patched to {target}, but array loaded at {actual}.");
            return data;
        }

        T[] Read<T>(XPointer<T[]> ptr, int n, int width, string field, Func<FastFileCursor,T> item, int alignment = 4)
        {
            var data = Load(ptr.Untyped, n, width, alignment, field, out _);
            return Rows(n, new(data), item);
        }

        T[] Runtime<T>(Func<T[]> read)
        {
            using var runtime = map.Enter(XFileBlockType.RUNTIME);
            return read();
        }

        int count = Length(definitions, "defCount");
        var bytes = Load(defs.Untyped, count, FxGlassDef.SerializedSize, 4, "defs", out var first, true);
        var materials = Rows(count, new(bytes, first), r => Definition(r, cursor, context));
        int pieces = Length(limit, "pieceLimit"), mask = Length(words, "pieceWordCount"),
            cellCount = Length(cells, "cellCount");

        var system = new FxGlassSystem
        {
            Offset = address, Time = time, PrevTime = prev, DefCount = definitions, PieceLimit = limit,
            PieceWordCount = words, InitPieceCount = initial, CellCount = cells, ActivePieceCount = active,
            FirstFreePiece = free, GeoDataLimit = capacity, GeoDataCount = used, InitGeoDataCount = initialGeo,
            NeedToCompactData = compact, InitCount = init, Pad66 = pad,
            EffectChanceAccum = chance, LastPieceDeletionTime = last,
            DefsPointer = defs, Defs = materials,
            PiecePlacesPointer = places,
            PiecePlaces = Runtime(() => Read(places, pieces, FxGlassPiecePlace.SerializedSize, "piecePlaces", Place)),
            PieceStatesPointer = states,
            PieceStates = Runtime(() => Read(states, pieces, FxGlassPieceState.SerializedSize, "pieceStates", State)),
            PieceDynamicsPointer = dynamics,
            PieceDynamics = Runtime(() => Read(dynamics, pieces, FxGlassPieceDynamics.SerializedSize, "pieceDynamics",
                r => new FxGlassPieceDynamics(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), Vector(r), Vector(r)))),
            GeoDataPointer = geo,
            GeoData = Runtime(() => Read(geo, Length(capacity, "geoDataLimit"), FxGlassGeometryData.SerializedSize, "geoData", Geometry)),
            IsInUsePointer = inUse, IsInUse = Runtime(() => Read(inUse, mask, 4, "isInUse", r => r.ReadUInt32())),
            CellBitsPointer = bits,
            CellBits = Runtime(() => Read(bits, checked(cellCount * mask), 4, "cellBits", r => r.ReadUInt32())),
            VisDataPointer = vis,
            VisData = Runtime(() => Load(vis.Untyped, Round(pieces, 16), 1, 16, "visData", out _)),
            LinkOrgPointer = origins,
            LinkOrg = Runtime(() => Read(origins, pieces, 12, "linkOrg", Vector)),
            HalfThicknessPointer = thickness,
            HalfThickness = Runtime(() => Read(thickness, Round(pieces, 4), 4, "halfThickness", r => r.ReadSingle(), 16)),
            LightingHandlesPointer = lights,
            LightingHandles = Read(lights, Length(initial, "initPieceCount"), 2, "lightingHandles", r => r.ReadUInt16(), 2),
            InitPieceStatesPointer = initStates,
            InitPieceStates = Read(initStates, Length(initial, "initPieceCount"),
                FxGlassInitPieceState.SerializedSize, "initPieceStates", Initial),
            InitGeoDataPointer = initGeo,
            InitGeoData = Read(initGeo, Length(initialGeo, "initGeoDataCount"), FxGlassGeometryData.SerializedSize, "initGeoData", Geometry)
        };
        return new()
        {
            Offset = offset, RuntimeAddress = expectedRootAddress, NamePointer = name, Name = title, GlassSystem = system
        };
    }

    FxGlassDef Definition(FastFileCursor data, FastFileCursor source, DbLoadExecutionContext db)
    {
        int start = data.Offset;
        int address = Position(data, nameof(FxGlassDef));
        var half = data.ReadSingle();
        var u = UV(data);
        var v = UV(data);
        var color = data.ReadUInt32();
        XPointer<T> Alias<T>() => db.PointerReader.ReadPointer<T>(data, XPointerResolutionMode.AliasCell);
        var normal = Alias<MaterialAsset>();
        var broken = Alias<MaterialAsset>();
        var preset = Alias<PhysPresetAsset>();
        float radius = data.ReadSingle(), shards = data.ReadSingle();
        Size(nameof(FxGlassDef), data.Offset - start, FxGlassDef.SerializedSize);
        return new()
        {
            Offset = address, HalfThickness = half, TexVecs = [u, v], Color = color,
            InvHighMipRadius = radius, ShatteredInvHighMipRadius = shards,
            PhysPresetPointer = preset, PhysPreset = physics.LoadFromPointer(source, preset.Untyped, db),
            MaterialPointer = normal, Material = surfaces.LoadFromPointer(source, normal.Untyped, db),
            MaterialShatteredPointer = broken, MaterialShattered = surfaces.LoadFromPointer(source, broken.Untyped, db)
        };
    }

    static Vec2 UV(FastFileCursor r) => new(r.ReadSingle(), r.ReadSingle());

    static FxGlassGeometryData Geometry(FastFileCursor r) => new(r.ReadUInt32());

    static FxSpatialFrame Frame(FastFileCursor r) =>
        new(new FxQuat(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), Vector(r));

    static FxGlassPiecePlace Place(FastFileCursor r)
    {
        var pose = Frame(r);
        return new(pose, r.ReadSingle(), BitConverter.SingleToUInt32Bits(pose.Quat.X));
    }

    static FxGlassPieceState State(FastFileCursor r) => new()
    {
        TexCoordOrigin = UV(r), SupportMask = r.ReadUInt32(), InitIndex = r.ReadUInt16(),
        GeoDataStart = r.ReadUInt16(), DefIndex = r.ReadByte(), Pad11 = r.ReadBytes(5),
        VertCount = r.ReadByte(), HoleDataCount = r.ReadByte(), CrackDataCount = r.ReadByte(),
        FanDataCount = r.ReadByte(), Flags = r.ReadUInt16(), AreaX2 = r.ReadSingle()
    };

    static FxGlassInitPieceState Initial(FastFileCursor r) => new()
    {
        Frame = Frame(r), Radius = r.ReadSingle(), TexCoordOrigin = UV(r),
        SupportMask = r.ReadUInt32(), AreaX2 = r.ReadSingle(), DefIndex = r.ReadByte(),
        VertCount = r.ReadByte(), FanDataCount = r.ReadByte(), Pad33 = r.ReadByte()
    };
}
