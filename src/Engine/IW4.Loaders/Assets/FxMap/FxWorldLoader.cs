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

// FxGlassSystem child arrays follow the proven PS3 inline loading path. Packed offsets are rejected.
public sealed class FxWorldLoader() : XAssetLoader<FxWorldAsset>(XAssetType.FxMap, FxWorldAsset.SerializedSize, "FxWorld")
{
    readonly MaterialLoader surfaces = new();
    readonly PhysPresetLoader physics = new();
    protected override bool ValidatePackedPointerRange => false;

    static int Length(uint value, string name) => value <= int.MaxValue ? (int)value :
        throw new InvalidDataException($"{name} {value} exceeds supported managed count range.");

    static int Round(int value, int unit) => checked((value + unit - 1) & -unit);

    static int Position(FastFileCursor data, string name) =>
        data.AddressAt(data.Offset)?.Offset ??
        throw new InvalidDataException($"{name} cursor has no destination block address.");

    protected override FxWorldAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        int offset = cursor.Offset;
        var map = new MapInput(cursor, context);
        var header = map.Root(expectedRootAddress, SerializedSize, AssetName);
        var name = map.Direct<string>(header);
        int start = header.Offset;
        int address = Position(header, nameof(FxGlassSystem));
        int time = header.ReadInt32(), prev = header.ReadInt32();
        uint definitions = header.ReadUInt32(), limit = header.ReadUInt32(), words = header.ReadUInt32(),
            initial = header.ReadUInt32(), cells = header.ReadUInt32(), active = header.ReadUInt32(),
            free = header.ReadUInt32(), capacity = header.ReadUInt32(), used = header.ReadUInt32(), initialGeo = header.ReadUInt32();

        XPointer<T[]> ArrayPointer<T>() => map.Direct<T[]>(header);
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
        byte compact = header.ReadByte(), init = header.ReadByte();
        var pad = header.ReadUInt16();
        var chance = header.ReadSingle();
        var last = header.ReadInt32();
        Size(nameof(FxGlassSystem), header.Offset - start, FxGlassSystem.SerializedSize);
        Size(AssetName, header.Offset, SerializedSize);

        using var block = map.Enter();
        var title = map.Text(name);

        byte[] Load(XPointerReference pointer, int count, int width, int alignment, string field,
            out XBlockAddress target, bool definition = false)
        {
            string key = "FxGlassSystem." + field;
            int length;
            switch (pointer.Type)
            {
                case PointerType.Null:
                    RequireEmpty(key, count);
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
                    length = definition ? 0 : checked(width * count);
                    target = context.PointerReader.PatchInlinePointerCell(pointer, alignment);
                    if (definition)
                        length = checked(width * count);
                    break;
                case PointerType.Offset:
                    throw new InvalidDataException($"{key} pointer 0x{pointer.Raw:X8} is packed, but PS3 Load_FxGlassSystem only proves null/non-null inline array loading.");
                default:
                    throw new InvalidDataException($"{key} pointer 0x{pointer.Raw:X8} is not inline/insert/null.");
            }
            var data = context.Blocks.Load(cursor, length, out var actual);
            if (target != actual)
                throw new InvalidDataException($"{key} pointer patched to {target}, but array loaded at {actual}.");
            return data;
        }

        T[] Read<T>(XPointer<T[]> ptr, int count, int width, string field, Func<FastFileCursor,T> item, int alignment = 4)
        {
            var data = Load(ptr.Untyped, count, width, alignment, field, out _);
            return Rows(count, new(data), item);
        }

        T[] Runtime<T>(Func<T[]> read)
        {
            using var runtime = map.Enter(XFileBlockType.RUNTIME);
            return read();
        }

        int count = Length(definitions, "defCount");
        var bytes = Load(defs.Untyped, count, FxGlassDef.SerializedSize, 4, "defs", out var first, true);
        var materials = Rows(count, new(bytes, first), row => Definition(row, cursor, context));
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
                row => new FxGlassPieceDynamics(row.ReadInt32(), row.ReadInt32(), row.ReadInt32(), Vector(row), Vector(row)))),
            GeoDataPointer = geo,
            GeoData = Runtime(() => Read(geo, Length(capacity, "geoDataLimit"), FxGlassGeometryData.SerializedSize, "geoData", Geometry)),
            IsInUsePointer = inUse, IsInUse = Runtime(() => Read(inUse, mask, 4, "isInUse", row => row.ReadUInt32())),
            CellBitsPointer = bits,
            CellBits = Runtime(() => Read(bits, checked(cellCount * mask), 4, "cellBits", row => row.ReadUInt32())),
            VisDataPointer = vis,
            VisData = Runtime(() => Load(vis.Untyped, Round(pieces, 16), 1, 16, "visData", out _)),
            LinkOrgPointer = origins,
            LinkOrg = Runtime(() => Read(origins, pieces, 12, "linkOrg", Vector)),
            HalfThicknessPointer = thickness,
            HalfThickness = Runtime(() => Read(thickness, Round(pieces, 4), 4, "halfThickness", row => row.ReadSingle(), 16)),
            LightingHandlesPointer = lights,
            LightingHandles = Read(lights, Length(initial, "initPieceCount"), 2, "lightingHandles", row => row.ReadUInt16(), 2),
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
        var texCoordU = UV(data);
        var texCoordV = UV(data);
        var color = data.ReadUInt32();
        XPointer<T> Alias<T>() => db.PointerReader.ReadPointer<T>(data, XPointerResolutionMode.AliasCell);
        var normal = Alias<MaterialAsset>();
        var broken = Alias<MaterialAsset>();
        var preset = Alias<PhysPresetAsset>();
        float radius = data.ReadSingle(), shards = data.ReadSingle();
        Size(nameof(FxGlassDef), data.Offset - start, FxGlassDef.SerializedSize);
        return new()
        {
            Offset = address, HalfThickness = half, TexVecs = [texCoordU, texCoordV], Color = color,
            InvHighMipRadius = radius, ShatteredInvHighMipRadius = shards,
            PhysPresetPointer = preset, PhysPreset = physics.LoadFromPointer(source, preset.Untyped, db),
            MaterialPointer = normal, Material = surfaces.LoadFromPointer(source, normal.Untyped, db),
            MaterialShatteredPointer = broken, MaterialShattered = surfaces.LoadFromPointer(source, broken.Untyped, db)
        };
    }

    static Vec2 UV(FastFileCursor row) => new(row.ReadSingle(), row.ReadSingle());

    static FxGlassGeometryData Geometry(FastFileCursor row) => new(row.ReadUInt32());

    static FxSpatialFrame Frame(FastFileCursor row) =>
        new(new FxQuat(row.ReadSingle(), row.ReadSingle(), row.ReadSingle(), row.ReadSingle()), Vector(row));

    static FxGlassPiecePlace Place(FastFileCursor row)
    {
        var pose = Frame(row);
        return new(pose, row.ReadSingle(), BitConverter.SingleToUInt32Bits(pose.Quat.X));
    }

    static FxGlassPieceState State(FastFileCursor row) => new()
    {
        TexCoordOrigin = UV(row), SupportMask = row.ReadUInt32(), InitIndex = row.ReadUInt16(),
        GeoDataStart = row.ReadUInt16(), DefIndex = row.ReadByte(), Pad11 = row.ReadBytes(5),
        VertCount = row.ReadByte(), HoleDataCount = row.ReadByte(), CrackDataCount = row.ReadByte(),
        FanDataCount = row.ReadByte(), Flags = row.ReadUInt16(), AreaX2 = row.ReadSingle()
    };

    static FxGlassInitPieceState Initial(FastFileCursor row) => new()
    {
        Frame = Frame(row), Radius = row.ReadSingle(), TexCoordOrigin = UV(row),
        SupportMask = row.ReadUInt32(), AreaX2 = row.ReadSingle(), DefIndex = row.ReadByte(),
        VertCount = row.ReadByte(), FanDataCount = row.ReadByte(), Pad33 = row.ReadByte()
    };
}
