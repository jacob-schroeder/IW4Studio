using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Game.Codecs.GfxMap;
using IW4.Game.IO;
using Bounds = IW4.Game.Math.Bounds;
using Vec3 = IW4.Game.Math.Vec3;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Loaders.Assets.Image;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Assets.XModel;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using static IW4.Game.Zone.XFileBlockType;

namespace IW4.Loaders.Assets.GfxMap;

public sealed class GfxWorldLoader : XAssetLoader<GfxWorldAsset>
{
    readonly MaterialLoader materials = new();
    readonly XModelLoader models = new();
    readonly GfxImageLoader images = new();

    public GfxWorldLoader() : base(XAssetType.GfxMap, GfxWorldAsset.SerializedSize, "GfxWorld") { }

    protected override GfxWorldAsset? ResolvePackedPointer(XPointerReference pointer,
        DbLoadExecutionContext context, bool requireAsset)
    {
        context.PointerReader.ValidateOffsetPointerRange<GfxWorldAsset>(pointer, SerializedSize, AssetName);
        if (context.ResolveCanonicalAsset<GfxWorldAsset>(pointer, AssetType) is GfxWorldAsset hit)
        {
            context.PatchCanonicalAssetPointerCellIfPresent(pointer, hit, "Canonical GfxWorld has no runtime address.");
            return hit;
        }
        return HandleUnresolvedReference(pointer, context, requireAsset);
    }

    protected override GfxWorldAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context) =>
        new Reader(cursor, context, this).World(expectedRootAddress);

    static int Size(uint count, string field) => count <= int.MaxValue ? (int)count :
        throw new InvalidDataException($"{field} {count} exceeds supported managed count range.");

    static int Size(int count, string field) => count >= 0 ? count :
        throw new InvalidDataException($"{field} {count} is negative.");

    static void Finish(FastFileCursor cursor, int length, string type)
    {
        if (cursor.Offset != length)
            throw new InvalidDataException($"{type} consumed 0x{cursor.Offset:X} bytes instead of 0x{length:X}.");
    }

    static T[] Build<T>(int length, Func<int,T> make)
    {
        T[] result = new T[length];
        for (int index = 0; index < length; ++index) result[index] = make(index);
        return result;
    }

    static float[] Floats(FastFileCursor cursor, int count = 3)
    {
        var data = new float[count];
        foreach (ref float component in data.AsSpan()) component = cursor.ReadSingle();
        return data;
    }
    static Vec3 Vector(FastFileCursor cursor) => new() { X = cursor.ReadSingle(), Y = cursor.ReadSingle(), Z = cursor.ReadSingle() };
    static Bounds Box(FastFileCursor cursor) => new() { MidPoint = Vector(cursor), HalfSize = Vector(cursor) };

    readonly record struct Slice(ReadOnlyMemory<byte> Bytes, XBlockAddress Address, int Count)
    {
        public T[] Rows<T>(Func<FastFileCursor,int,T> read, string? addressedType = null)
        {
            var cursor = addressedType == null ? new FastFileCursor(Bytes) : new FastFileCursor(Bytes, Address);
            var result = new T[Count];
            for (int i = 0; i < Count; i++) result[i] = read(cursor, i);
            if (addressedType != null) Finish(cursor, Bytes.Length, addressedType + "[]");
            return result;
        }
        public ushort[] Shorts() => Rows(static (row, _) => row.ReadUInt16());
        public uint[] Words() => Rows(static (row, _) => row.ReadUInt32());
        public IReadOnlyList<T> PayloadRows<T>(Func<FastFileCursor, T> read) =>
            DependencyArray<T>.Read(Bytes, Count, read);
    }

    sealed class Reader(FastFileCursor input, DbLoadExecutionContext db, GfxWorldLoader? owner = null)
    {
        XPointer<T> Direct<T>(FastFileCursor cursor) => db.PointerReader.ReadPointer<T>(cursor, XPointerResolutionMode.Direct);
        XPointer<T> Alias<T>(FastFileCursor cursor) => db.PointerReader.ReadPointer<T>(cursor, XPointerResolutionMode.AliasCell);
        GfxImageAsset? Image(XPointer<GfxImageAsset> pointer) => owner!.images.LoadFromPointer(input, pointer.Untyped, db);
        MaterialAsset? Material(XPointer<MaterialAsset> pointer) => owner!.materials.LoadFromPointer(input, pointer.Untyped, db);

        // The PS3 GfxWorld body establishes inline loading for these child arrays. Reject packed offsets here.
        Slice Inline(XPointerReference pointer, int count, int stride, string field, int alignment, bool payload = false)
        {
            if (count < 0) throw new InvalidDataException($"{field} has negative count {count}.");
            switch (pointer.Type)
            {
                case PointerType.Null when count == 0: return new(default, db.Blocks.CurrentAddress, 0);
                case PointerType.Null: throw new InvalidDataException($"{field} is null with non-zero count {count}.");
                case PointerType.Offset: throw new InvalidDataException($"{field} pointer 0x{pointer.Raw:X8} is packed, but the PS3 GfxWorld body proves inline child-array loading for this field.");
                case PointerType.Inline:
                case PointerType.Insert:
                    int bytes = checked(stride * count);
                    var patched = db.PointerReader.PatchInlinePointerCell(pointer, alignment);
                    var start = db.Blocks.CurrentAddress;
                    var data = payload ? db.Blocks.LoadPayload(input, bytes, retain: stride == 1)
                        : db.Blocks.LoadMemory(input, bytes, out _);
                    if (patched != start)
                        throw new InvalidDataException($"{field} pointer patched to {patched}, but payload loaded at {start}.");
                    return new(data, patched, count);
                default: throw new InvalidDataException($"{field} pointer 0x{pointer.Raw:X8} is not inline/insert/null.");
            }
        }

        Slice Take<T>(XPointer<T> pointer, int count, int width, string field, int alignment = 4,
            XFileBlockType? block = null, bool payload = false)
        {
            if (!block.HasValue) return Inline(pointer.Untyped, count, width, field, alignment, payload);
            db.Blocks.Push(block.Value);
            try { return Inline(pointer.Untyped, count, width, field, alignment, payload); }
            finally { db.Blocks.Pop(); }
        }

        static IReadOnlyList<byte> Payload(Slice slice) => DbStreamState.ReadOnlyBytes(slice.Bytes);

        uint[] Bits(XPointer<uint[]> pointer, int count, string field, int align = 4) =>
            Take(pointer, count, 4, "GfxWorld." + field, align, RUNTIME).Words();

        IReadOnlyList<ushort> Indices(XPointer<ushort[]> pointer, int count, string field) =>
            DependencyArray<ushort>.Read(Inline(pointer.Untyped, count, 2, field, 2, payload: true).Bytes,
                count, static row => row.ReadUInt16());

        public ushort[] SharedIndices(XPointerReference pointer, int count, int alignment, string field)
        {
            if (pointer.Type != PointerType.Offset) return Inline(pointer, count, 2, field, alignment).Shorts();
            int length = checked(2 * count);
            db.PointerReader.ValidateOffsetPointerRange<ushort[]>(pointer, length, field);
            if (pointer.PackedAddress is not XBlockAddress at)
                throw new InvalidDataException($"Offset pointer 0x{pointer.Raw:X8} has no packed address for {field}.");
            var source = new FastFileCursor(db.Blocks.ReadBytes(at, length), at);
            return Build(count, _ => source.ReadUInt16());
        }

        public GfxWorldAsset World(XBlockAddress expected)
        {
            int start = input.Offset;
            var bytes = db.Blocks.Load(input, GfxWorldAsset.SerializedSize, out XBlockAddress at);
            if (at != expected)
                throw new InvalidDataException($"GfxWorld pointer patched to {expected}, but root loaded at {at}.");

            // Read all root pointer cells before following any of them.
            var header = new FastFileCursor(bytes, at);
            XPointer<T> P<T>() => Direct<T>(header);
            var name = P<string>();
            var basename = P<string>();
            int planes = header.ReadInt32(), nodes = header.ReadInt32(), surfaces = header.ReadInt32();
            uint skyCount = header.ReadUInt32();
            var sky = P<GfxSky[]>();
            int sunIndex = header.ReadInt32(), lights = header.ReadInt32();
            int litDecal = header.ReadInt32(), decal = header.ReadInt32(), effectAuto = header.ReadInt32(), distortion = header.ReadInt32();
            int cells = header.ReadInt32();
            var plane = P<DpvsPlane[]>();
            var node = P<ushort[]>();
            var scene = P<uint[]>();
            var counts = P<GfxCellTreeCount[]>();
            var tree = P<GfxAabbTree[]>();
            var cell = P<GfxCell[]>();
            var draw = Draw(header);
            var grid = new GfxLightGrid
            {
                HasLightRegionsRaw = header.ReadUInt32(), SunPrimaryLightIndex = header.ReadUInt32(),
                Mins = Build(3, _ => header.ReadUInt16()), Maxs = Build(3, _ => header.ReadUInt16()),
                RowAxis = (GfxLightGridHorizontalAxis)header.ReadUInt32(), ColAxis = (GfxLightGridHorizontalAxis)header.ReadUInt32(),
                RowDataStartPointer = P<ushort[]>(),
                RawRowDataSize = header.ReadUInt32(), RawRowDataPointer = P<byte[]>(),
                EntryCount = header.ReadUInt32(), EntriesPointer = P<GfxLightGridEntry[]>(),
                ColorCount = header.ReadUInt32(), ColorsPointer = P<GfxLightGridColors[]>()
            };
            int modelCount = header.ReadInt32();
            var brush = P<GfxBrushModel[]>();
            var mins = Floats(header);
            var maxs = Floats(header);
            uint checksum = header.ReadUInt32();
            int memoryCount = header.ReadInt32();
            var memory = P<MaterialMemory[]>();
            var sun = Sun(header);
            var matrix = Floats(header, 16);
            var outdoor = Alias<GfxImageAsset>(header);
            var caster = P<uint[]>();
            var caster2 = P<uint[]>();
            var dynModels = P<GfxSceneDynModel[]>();
            var dynBrushes = P<GfxSceneDynBrush[]>();
            var shadow = P<uint[]>();
            var modelShadowVis = P<uint[]>();
            var brushShadowVis = P<uint[]>();
            var forModel = P<byte[]>();
            var shadowGeometry = P<GfxShadowGeometry[]>();
            var region = P<GfxLightRegion[]>();
            var dpvs = Static(header, surfaces);
            var wordCounts = Build(2, _ => header.ReadUInt32());
            var clients = Build(2, _ => header.ReadUInt32());
            var cellBits = Build(2, _ => P<uint[]>());
            var vis = Build(6, _ => P<byte[]>());
            uint vertexChecksum = header.ReadUInt32(), heroes = header.ReadUInt32();
            var hero = P<GfxHeroOnlyLight[]>();
            var fog = (FogTypesAllowed)header.ReadByte();
            var pad = header.ReadBytes(3);
            int capacity = header.ReadInt32();
            var arenaA = P<byte[]>();
            var arenaB = P<byte[]>();
            Finish(header, GfxWorldAsset.SerializedSize, "GfxWorld");

            IReadOnlyList<byte> Arena(XPointer<byte[]> ptr, string suffix) =>
                Payload(Take(ptr, checked(capacity + 4096), 1, "GfxWorld.fragmentProgramUploadArena" + suffix, 4096, VIRTUAL));

            db.Blocks.Push(LARGE);
            try
            {
                var full = db.PointerReader.LoadXString(input, name);
                var shortName = db.PointerReader.LoadXString(input, basename);
                var skies = Take(sky, Size(skyCount, "skyCount"), GfxSky.SerializedSize, "GfxWorld.skies").Rows(Sky, "GfxSky");
                Size(cells, "cellCount");
                var visibility = new GfxWorldDpvsPlanes
                {
                    CellCount = cells, PlanesPointer = plane, NodesPointer = node, SceneEntCellBitsPointer = scene,
                    Planes = Take(plane, planes, DpvsPlane.SerializedSize, "GfxWorld.dpvsPlanes.planes").Rows(
                        (row, _) => new DpvsPlane(row.ReadSingle(), row.ReadSingle(), row.ReadSingle(), row.ReadSingle(),
                            row.ReadByte(), row.ReadByte(), row.ReadUInt16())),
                    Nodes = Indices(node, nodes, "GfxWorld.dpvsPlanes.nodes"),
                    SceneEntCellBits = Bits(scene, cells << 9, "dpvsPlanes.sceneEntCellBits")
                };
                var sizes = Take(counts, cells, GfxCellTreeCount.SerializedSize, "GfxWorld.cellTreeCounts")
                    .Rows((row, _) => new GfxCellTreeCount(row.ReadUInt32()));
                var trees = Take(tree, cells, GfxCellTree.SerializedSize, "GfxWorld.cellTrees", 128)
                    .Rows((row, i) => Tree(row, i, sizes[i]), "GfxCellTree");
                var cellData = Take(cell, cells, GfxCell.SerializedSize, "GfxWorld.cells").Rows(Cell, "GfxCell");
                var drawing = draw();
                var lighting = Grid(grid);
                var models = Take(brush, modelCount, GfxBrushModel.SerializedSize, "GfxWorld.models").Rows((row, _) =>
                    new GfxBrushModel
                    {
                        WritableMins = Floats(row), WritableMaxs = Floats(row), BoundsMins = Floats(row), BoundsMaxs = Floats(row),
                        Radius = row.ReadSingle(), SurfaceCount = row.ReadUInt16(), StartSurfIndex = row.ReadUInt16()
                    });
                var usage = Take(memory, memoryCount, MaterialMemory.SerializedSize, "GfxWorld.materialMemory").Rows((row, _) =>
                {
                    var materialPointer = Alias<MaterialAsset>(row);
                    return new MaterialMemory
                    {
                        MaterialPointer = materialPointer, Memory = row.ReadInt32(), Material = Material(materialPointer)
                    };
                }, "MaterialMemory");
                var flare = sun();
                var image = Image(outdoor);
                int words = checked(cells + 31) >> 5;
                var casts = Bits(caster, checked(cells * words), "cellCasterBits");
                var casts2 = Bits(caster2, words, "cellCasterBits2");
                int dynamicModelCount = Size(clients[0], "dynEntClientCount[0]"), dynamicBrushCount = Size(clients[1], "dynEntClientCount[1]");
                var modelData = Take(dynModels, dynamicModelCount, GfxSceneDynModel.SerializedSize, "GfxWorld.sceneDynModels", 4, RUNTIME)
                    .Rows((row, _) => new GfxSceneDynModel(row.ReadUInt16(), row.ReadUInt16(), row.ReadUInt16()));
                var brushData = Take(dynBrushes, dynamicBrushCount, GfxSceneDynBrush.SerializedSize, "GfxWorld.sceneDynBrushes", 4, RUNTIME)
                    .Rows((row, _) => new GfxSceneDynBrush(row.ReadUInt16(), row.ReadUInt16()));
                int span = checked(lights - sunIndex);
                if (span < 0)
                    throw new InvalidDataException($"GfxWorld primary light range is inverted: sunPrimaryLightIndex={sunIndex}, count={lights}.");
                int other = span > 0 ? span - 1 : 0;

                return new GfxWorldAsset
                {
                    Offset = start, RuntimeAddress = at,
                    NamePointer = name, BaseNamePointer = basename, Name = full, BaseName = shortName,
                    PlaneCount = planes, NodeCount = nodes, SurfaceCount = surfaces, DpvsPlanes = visibility,
                    SkyCount = skyCount, SkiesPointer = sky, Skies = skies,
                    SunPrimaryLightIndex = sunIndex, PrimaryLightCount = lights,
                    SortKeyLitDecal = litDecal, SortKeyEffectDecal = decal, SortKeyEffectAuto = effectAuto, SortKeyDistortion = distortion,
                    CellTreeCountsPointer = counts, CellTreeCounts = sizes, CellTreesPointer = tree, CellTrees = trees,
                    CellsPointer = cell, Cells = cellData, WorldDraw = drawing, LightGrid = lighting,
                    ModelCount = modelCount, ModelsPointer = brush, Models = models, Mins = mins, Maxs = maxs, Checksum = checksum,
                    MaterialMemoryCount = memoryCount, MaterialMemoryPointer = memory, MaterialMemory = usage,
                    Sun = flare, OutdoorLookupMatrix = matrix, OutdoorImagePointer = outdoor, OutdoorImage = image,
                    CellCasterBitsPointer = caster, CellCasterBits = casts, CellCasterBits2Pointer = caster2, CellCasterBits2 = casts2,
                    SceneDynModelPointer = dynModels, SceneDynModels = modelData, SceneDynBrushPointer = dynBrushes, SceneDynBrushes = brushData,
                    PrimaryLightEntityShadowVisPointer = shadow,
                    PrimaryLightEntityShadowVis = Bits(shadow, checked(other * 8192), "primaryLightEntityShadowVis"),
                    PrimaryLightDynEntShadowVis0Pointer = modelShadowVis,
                    PrimaryLightDynEntShadowVis0 = Bits(modelShadowVis, checked(other * dynamicModelCount), "primaryLightDynEntShadowVis0"),
                    PrimaryLightDynEntShadowVis1Pointer = brushShadowVis,
                    PrimaryLightDynEntShadowVis1 = Bits(brushShadowVis, checked(other * dynamicBrushCount), "primaryLightDynEntShadowVis1"),
                    PrimaryLightForModelDynEntPointer = forModel,
                    PrimaryLightForModelDynEnt = Payload(Take(forModel, dynamicModelCount, 1, "GfxWorld.primaryLightForModelDynEnt", 1, RUNTIME)),
                    ShadowGeomPointer = shadowGeometry, ShadowGeom = Take(shadowGeometry, lights, GfxShadowGeometry.SerializedSize, "GfxWorld.shadowGeom")
                        .Rows(Shadow, "GfxShadowGeometry"),
                    LightRegionPointer = region, LightRegions = Take(region, lights, GfxLightRegion.SerializedSize, "GfxWorld.lightRegions")
                        .Rows(Region, "GfxLightRegion"),
                    Dpvs = dpvs(), DpvsDyn = Dynamic(cells, wordCounts, clients, cellBits, vis),
                    MapVertexChecksum = vertexChecksum, HeroOnlyLightCount = heroes, HeroOnlyLightsPointer = hero,
                    HeroOnlyLights = Take(hero, Size(heroes, "heroOnlyLightCount"), GfxHeroOnlyLight.SerializedSize, "GfxWorld.heroOnlyLights").Rows(Hero),
                    FogTypesAllowed = fog, Pad279To27B = pad, FragmentProgramUploadCapacity = capacity,
                    FragmentProgramUploadArenaAPointer = arenaA, FragmentProgramUploadArenaA = Arena(arenaA, "A"),
                    FragmentProgramUploadArenaBPointer = arenaB, FragmentProgramUploadArenaB = Arena(arenaB, "B")
                };
            }
            finally { db.Blocks.Pop(); }
        }

        GfxSky Sky(FastFileCursor row, int i)
        {
            int surfaceCount = row.ReadInt32();
            var first = Direct<int[]>(row);
            var image = Alias<GfxImageAsset>(row);
            return new GfxSky
            {
                SkySurfCount = surfaceCount, SkyStartSurfsPointer = first, SkyImagePointer = image, SkySamplerState = row.ReadInt32(),
                SkyStartSurfs = Take(first, surfaceCount, 4, $"GfxWorld.skies[{i}].skyStartSurfs").Rows((indexRow, _) => indexRow.ReadInt32()),
                SkyImage = Image(image)
            };
        }

        GfxCellTree Tree(FastFileCursor row, int i, GfxCellTreeCount count)
        {
            var root = Direct<GfxAabbTree[]>(row);
            int treeCount = Size(count.AabbTreeCount, $"cellTreeCounts[{i}].aabbTreeCount");
            string field = $"GfxWorld.cellTrees[{i}].aabbTrees";
            var trees = Take(root, treeCount, GfxAabbTree.SerializedSize, field).Rows((treeRow, j) =>
            {
                var bounds = Box(treeRow);
                ushort children = treeRow.ReadUInt16(), surfaces = treeRow.ReadUInt16(), first = treeRow.ReadUInt16(), models = treeRow.ReadUInt16();
                var indices = Direct<ushort[]>(treeRow);
                return new GfxAabbTree
                {
                    Bounds = bounds, ChildCount = children, SurfaceCount = surfaces, StartSurfIndex = first,
                    SModelIndexCount = models, SModelIndexesPointer = indices, ChildrenOffset = treeRow.ReadInt32(),
                    SModelIndexes = SharedIndices(indices.Untyped, models, 2, $"{field}[{j}].smodelIndexes")
                };
            }, "GfxAabbTree");
            return new GfxCellTree { AabbTreesPointer = root, AabbTrees = trees };
        }

        GfxCell Cell(FastFileCursor row, int i)
        {
            var box = Box(row);
            int portalCount = row.ReadInt32();
            var portal = Direct<GfxPortal[]>(row);
            byte count = row.ReadByte();
            var pad = row.ReadBytes(3);
            var probes = Direct<byte[]>(row);
            string name = $"GfxWorld.cells[{i}]";
            return new GfxCell
            {
                Bounds = box, PortalCount = portalCount, PortalsPointer = portal,
                ReflectionProbeCount = count, Pad21 = pad, ReflectionProbesPointer = probes,
                Portals = Take(portal, portalCount, GfxPortal.SerializedSize, name + ".portals")
                    .Rows((portalRow, j) => Portal(portalRow, $"{name}.portals[{j}].vertices"), "GfxPortal"),
                ReflectionProbes = Payload(Take(probes, count, 1, name + ".reflectionProbes", 1, payload: true))
            };
        }

        GfxPortal Portal(FastFileCursor row, string field)
        {
            byte queued = row.ReadByte(), ancestor = row.ReadByte(), depth = row.ReadByte(), points = row.ReadByte();
            int hull = row.ReadInt32(), parent = row.ReadInt32();
            var plane = new GfxPortalPlane(row.ReadSingle(), row.ReadSingle(), row.ReadSingle(), row.ReadSingle());
            var vertices = Direct<GfxPortalVertex[]>(row);
            ushort cell = row.ReadUInt16();
            byte vertexCount = row.ReadByte();
            return new GfxPortal
            {
                IsQueued = queued != 0, IsAncestor = ancestor != 0, RecursionDepth = depth, HullPointCount = points,
                HullPointsRuntimePointer = hull, QueuedParentRuntimePointer = parent, Plane = plane, VerticesPointer = vertices,
                CellIndex = cell, VertexCount = vertexCount, Pad23 = row.ReadByte(), HullAxis = Floats(row, 6),
                Vertices = Take(vertices, vertexCount, GfxPortalVertex.SerializedSize, field)
                    .Rows((vertexRow, _) => new GfxPortalVertex(vertexRow.ReadSingle(), vertexRow.ReadSingle(), vertexRow.ReadSingle()))
            };
        }

        Func<GfxWorldDraw> Draw(FastFileCursor header)
        {
            var start = header.AddressAt(header.Offset);
            uint count = header.ReadUInt32();
            var images = Direct<GfxImageAsset[]>(header);
            var origins = Direct<GfxReflectionProbe[]>(header);
            var textures = Direct<GfxTexture[]>(header);
            int maps = header.ReadInt32();
            var lightmaps = Direct<GfxLightmapArray[]>(header);
            var primary = Direct<GfxTexture[]>(header);
            var secondary = Direct<GfxTexture[]>(header);
            var override1 = Alias<GfxImageAsset>(header);
            var override2 = Alias<GfxImageAsset>(header);
            uint vertices = header.ReadUInt32();
            var vertex = Direct<byte[]>(header);
            int vertexBuffer = header.ReadInt32(), vbOffset = header.ReadInt32();
            uint layers = header.ReadUInt32();
            var layer = Direct<byte[]>(header);
            int layerBuffer = header.ReadInt32(), lbOffset = header.ReadInt32(), indices = header.ReadInt32();
            var index = Direct<ushort[]>(header);
            int indexBuffer = header.ReadInt32();

            IReadOnlyList<GfxTexture> Textures(XPointer<GfxTexture[]> pointer, int textureCount, string field, out XBlockAddress? address)
            {
                int size = GfxTexture.SerializedSize;
                var slice = Take(pointer, textureCount, size, "GfxWorldDraw." + field, 4, RUNTIME);
                address = pointer.Untyped.Type == PointerType.Null ? null : slice.Address;
                return Array.AsReadOnly(Build(textureCount, i => GfxTextureCodec.Decode(slice.Bytes.Span.Slice(size * i, size))));
            }

            return () =>
            {
                int probeCount = Size(count, "reflectionProbeCount");
                var table = Take(images, probeCount, 4, "GfxWorldDraw.reflectionProbes");
                var aliases = new XPointer<GfxImageAsset>[probeCount];
                var probes = table.Rows((row, i) => Image(aliases[i] = Alias<GfxImageAsset>(row)), "GfxWorldDraw.reflectionProbes");
                var positions = Take(origins, probeCount, GfxReflectionProbe.SerializedSize, "GfxWorldDraw.reflectionProbeOrigins")
                    .Rows((row, _) => new GfxReflectionProbe(row.ReadSingle(), row.ReadSingle(), row.ReadSingle()));
                var reflection = Textures(textures, probeCount, "reflectionProbeTextures", out var reflectionAt);
                var mapsData = Take(lightmaps, maps, GfxLightmapArray.SerializedSize, "GfxWorldDraw.lightmaps").Rows((row, _) =>
                {
                    var primaryPointer = Alias<GfxImageAsset>(row);
                    var secondaryPointer = Alias<GfxImageAsset>(row);
                    return new GfxLightmapArray
                    {
                        PrimaryPointer = primaryPointer, SecondaryPointer = secondaryPointer,
                        Primary = Image(primaryPointer), Secondary = Image(secondaryPointer)
                    };
                }, "GfxLightmapArray");
                var first = Textures(primary, maps, "lightmapPrimaryTextures", out var firstAt);
                var second = Textures(secondary, maps, "lightmapSecondaryTextures", out var secondAt);
                var aImage = Image(override1);
                var bImage = Image(override2);
                var vertexData = Take(vertex, checked(Size(vertices, "vertexCount") * 16), 1, "GfxWorldDraw.vertexData.vertices", 16, payload: true);
                var layerData = Take(layer, Size(layers, "vertexLayerDataSize"), 1, "GfxWorldDraw.vertexLayerData.data", 1, PHYSICAL, payload: true);
                return new GfxWorldDraw
                {
                    StagingAddress = start, ReflectionProbeCount = count, ReflectionProbeImagesPointer = images,
                    ReflectionProbeImagePointers = Array.AsReadOnly(aliases), ReflectionProbeImages = probes,
                    ReflectionProbeOriginsPointer = origins, ReflectionProbeOrigins = positions, ReflectionProbeTexturesPointer = textures,
                    ReflectionProbeTextures = reflection, ReflectionProbeTexturesAddress = reflectionAt,
                    LightmapCount = maps, LightmapsPointer = lightmaps, Lightmaps = mapsData,
                    LightmapPrimaryTexturesPointer = primary, LightmapPrimaryTextures = first, LightmapPrimaryTexturesAddress = firstAt,
                    LightmapSecondaryTexturesPointer = secondary, LightmapSecondaryTextures = second, LightmapSecondaryTexturesAddress = secondAt,
                    LightmapOverridePrimaryPointer = override1, LightmapOverridePrimary = aImage,
                    LightmapOverrideSecondaryPointer = override2, LightmapOverrideSecondary = bImage,
                    VertexCount = vertices, VertexData = new GfxWorldVertexData
                    {
                        WorldVbHandle = vertexBuffer, WorldVbOffset = vbOffset, VerticesPointer = vertex,
                        PackedVertices = Payload(vertexData), VerticesAddress = vertexData.Count > 0 ? vertexData.Address : null
                    },
                    VertexLayerDataSize = layers, VertexLayerData = new GfxWorldVertexLayerData
                    {
                        LayerVbHandle = layerBuffer, LayerVbOffset = lbOffset, DataPointer = layer,
                        PackedLayerData = Payload(layerData), DataAddress = layerData.Count > 0 ? layerData.Address : null
                    },
                    IndexCount = indices, IndicesPointer = index, IndexBufferRaw = indexBuffer,
                    Indices = Indices(index, indices, "GfxWorldDraw.indices")
                };
            };
        }

        public GfxLightGrid Grid(GfxLightGrid grid)
        {
            if (grid.Mins.Count < 3 || grid.Maxs.Count < 3)
                throw new InvalidDataException("GfxLightGrid mins/maxs were not parsed.");
            var xAxis = GfxLightGridHorizontalAxis.X;
            var yAxis = GfxLightGridHorizontalAxis.Y;
            if (!(grid.RowAxis == xAxis && grid.ColAxis == yAxis || grid.RowAxis == yAxis && grid.ColAxis == xAxis))
                throw new InvalidDataException($"GfxLightGrid has invalid horizontal axes {grid.RowAxis}/{grid.ColAxis}.");
            int axis = (int)grid.RowAxis;
            int rows = checked(1 + grid.Maxs[axis] - grid.Mins[axis]);
            return new GfxLightGrid
            {
                HasLightRegionsRaw = grid.HasLightRegionsRaw, SunPrimaryLightIndex = grid.SunPrimaryLightIndex,
                Mins = grid.Mins, Maxs = grid.Maxs, RowAxis = grid.RowAxis, ColAxis = grid.ColAxis,
                RowDataStartPointer = grid.RowDataStartPointer,
                RowDataStart = Indices(grid.RowDataStartPointer, rows, "GfxLightGrid.rowDataStart"),
                RawRowDataSize = grid.RawRowDataSize, RawRowDataPointer = grid.RawRowDataPointer,
                RawRowData = Payload(Take(grid.RawRowDataPointer, Size(grid.RawRowDataSize, "rawRowDataSize"), 1, "GfxLightGrid.rawRowData", 1, payload: true)),
                EntryCount = grid.EntryCount, EntriesPointer = grid.EntriesPointer,
                Entries = Take(grid.EntriesPointer, Size(grid.EntryCount, "entryCount"), GfxLightGridEntry.SerializedSize,
                    "GfxLightGrid.entries", payload: true)
                    .PayloadRows(static row => new GfxLightGridEntry(row.ReadUInt16(), row.ReadByte(), row.ReadByte())),
                ColorCount = grid.ColorCount, ColorsPointer = grid.ColorsPointer,
                Colors = Take(grid.ColorsPointer, Size(grid.ColorCount, "colorCount"), GfxLightGridColors.SerializedSize,
                    "GfxLightGrid.colors", payload: true)
                    .PayloadRows(static row => new GfxLightGridColors(
                        DbStreamState.ReadOnlyBytes(row.ReadMemory(GfxLightGridColors.SerializedSize))))
            };
        }

        Func<Sunflare> Sun(FastFileCursor row)
        {
            uint valid = row.ReadUInt32();
            var sprite = Alias<MaterialAsset>(row);
            var flare = Alias<MaterialAsset>(row);
            float size = row.ReadSingle(), min = row.ReadSingle(), minDot = row.ReadSingle();
            float max = row.ReadSingle(), maxDot = row.ReadSingle(), alpha = row.ReadSingle();
            int fadeIn = row.ReadInt32(), fadeOut = row.ReadInt32();
            float blindMin = row.ReadSingle(), blindMax = row.ReadSingle(), dark = row.ReadSingle();
            int blindIn = row.ReadInt32(), blindOut = row.ReadInt32();
            float glareMin = row.ReadSingle(), glareMax = row.ReadSingle(), light = row.ReadSingle();
            int glareIn = row.ReadInt32(), glareOut = row.ReadInt32();
            var pos = Floats(row);
            return () => new Sunflare
            {
                HasValidDataRaw = valid, SpriteMaterialPointer = sprite, FlareMaterialPointer = flare,
                SpriteMaterial = Material(sprite), FlareMaterial = Material(flare), SpriteSize = size,
                FlareMinSize = min, FlareMinDot = minDot, FlareMaxSize = max, FlareMaxDot = maxDot, FlareMaxAlpha = alpha,
                FlareFadeInTime = fadeIn, FlareFadeOutTime = fadeOut, BlindMinDot = blindMin, BlindMaxDot = blindMax,
                BlindMaxDarken = dark, BlindFadeInTime = blindIn, BlindFadeOutTime = blindOut,
                GlareMinDot = glareMin, GlareMaxDot = glareMax, GlareMaxLighten = light,
                GlareFadeInTime = glareIn, GlareFadeOutTime = glareOut, SunFxPosition = pos
            };
        }

        GfxShadowGeometry Shadow(FastFileCursor row, int i)
        {
            ushort surfaces = row.ReadUInt16(), models = row.ReadUInt16();
            var sorted = Direct<ushort[]>(row);
            var smodel = Direct<ushort[]>(row);
            return new GfxShadowGeometry
            {
                SurfaceCount = surfaces, SModelCount = models, SortedSurfIndexPointer = sorted, SModelIndexPointer = smodel,
                SortedSurfIndex = Indices(sorted, surfaces, $"GfxWorld.shadowGeom[{i}].sortedSurfIndex"),
                SModelIndex = Indices(smodel, models, $"GfxWorld.shadowGeom[{i}].smodelIndex")
            };
        }

        GfxLightRegion Region(FastFileCursor row, int i)
        {
            int count = row.ReadInt32();
            var hullPointer = Direct<GfxLightRegionHull[]>(row);
            string path = $"GfxWorld.lightRegions[{i}].hulls";
            var hulls = Take(hullPointer, count, GfxLightRegionHull.SerializedSize, path).Rows((hullRow, j) =>
            {
                var mid = Floats(hullRow, 9);
                var half = Floats(hullRow, 9);
                uint axisCount = hullRow.ReadUInt32();
                var axes = Direct<GfxLightRegionAxis[]>(hullRow);
                return new GfxLightRegionHull
                {
                    KdopMidPoint = mid, KdopHalfSize = half, AxisCount = axisCount, AxesPointer = axes,
                    Axes = Take(axes, Size(axisCount, $"{path}[{j}].axisCount"), GfxLightRegionAxis.SerializedSize, $"{path}[{j}].axes")
                        .Rows((axisRow, _) => new GfxLightRegionAxis
                        {
                            Dir = Floats(axisRow), MidPoint = axisRow.ReadSingle(), HalfSize = axisRow.ReadSingle()
                        })
                };
            }, "GfxLightRegionHull");
            return new GfxLightRegion { HullCount = count, HullsPointer = hullPointer, Hulls = hulls };
        }

        static GfxHeroOnlyLight Hero(FastFileCursor row, int _) => new()
        {
            Type = (GfxHeroOnlyLightType)row.ReadByte(), Reserved01To03 = row.ReadBytes(3),
            Color = Vector(row), Direction = Vector(row), Origin = Vector(row),
            Radius = row.ReadSingle(), CosHalfFovOuter = row.ReadSingle(), CosHalfFovInner = row.ReadSingle(), Exponent = row.ReadInt32()
        };

        Func<GfxWorldDpvsStatic> Static(FastFileCursor header, int count)
        {
            uint models = header.ReadUInt32(), surfaces = header.ReadUInt32(), begin = header.ReadUInt32(), end = header.ReadUInt32();
            var sizes = Build(8, _ => header.ReadUInt32());
            var modelVisPointers = Build(3, _ => Direct<uint[]>(header));
            var surfaceVisPointers = Build(3, _ => Direct<uint[]>(header));
            var sorted = Direct<ushort[]>(header);
            var inst = Direct<GfxStaticModelInst[]>(header);
            var surf = Direct<GfxSurface[]>(header);
            var bounds = Direct<GfxSurfaceBounds[]>(header);
            var draw = Direct<GfxStaticModelDrawInst[]>(header);
            var materials = Direct<GfxMapDrawSurf[]>(header);
            var shadow = Direct<uint[]>(header);
            uint usage = header.ReadUInt32();

            return () =>
            {
                int modelCount = Size(models, "smodelCount"), surfaceCount = Size(surfaces, "staticSurfaceCount");
                int mWords = Size(sizes[6], "smodelVisDataCount"), sWords = Size(sizes[7], "surfaceVisDataCount");
                var modelVis = Build<IReadOnlyList<uint>>(3, i => Bits(modelVisPointers[i], mWords, $"dpvs.smodelVisData[{i}]", 128));
                var surfVis = Build<IReadOnlyList<uint>>(3, i => Bits(surfaceVisPointers[i], sWords, $"dpvs.surfaceVisData[{i}]", 128));
                var order = Take(sorted, surfaceCount, 2, "GfxWorld.dpvs.sortedSurfIndex", 2);
                var indices = order.Shorts();
                var instances = Take(inst, modelCount, GfxStaticModelInst.SerializedSize, "GfxWorld.dpvs.smodelInsts")
                    .Rows((row, _) => new GfxStaticModelInst { Bounds = Box(row), LightingOrigin = Vector(row) });
                var geometry = Take(surf, count, GfxSurface.SerializedSize, "GfxWorld.dpvs.surfaces");
                var rows = geometry.Rows(Surface, "GfxSurface");
                var limits = Take(bounds, count, GfxSurfaceBounds.SerializedSize, "GfxWorld.dpvs.surfaceBounds");
                var boxes = limits.Rows((row, _) => new GfxSurfaceBounds
                {
                    Bounds = Box(row), MipRadius = row.ReadUInt16(),
                    InvHighMipRadius = row.ReadBytes(GfxSurfaceBounds.LayerSlotCount), TailPadding = row.ReadByte()
                });
                var draws = Take(draw, modelCount, GfxStaticModelDrawInst.SerializedSize, "GfxWorld.dpvs.smodelDrawInsts")
                    .Rows(Instance, "GfxStaticModelDrawInst");
                var mats = Take(materials, count, GfxMapDrawSurf.SerializedSize, "GfxWorld.dpvs.surfaceMaterials", 8, RUNTIME);
                var drawsBySurface = mats.Rows((row, _) => new GfxMapDrawSurf(row.ReadUInt64()));
                var shades = Take(shadow, sWords, 4, "GfxWorld.dpvs.surfaceCastsSunShadow", 128, RUNTIME);
                return new GfxWorldDpvsStatic
                {
                    SModelCount = models, StaticSurfaceCount = surfaces, LitSurfsBegin = begin, LitSurfsEnd = end,
                    VisibilityCounts = sizes, SModelVisDataPointers = modelVisPointers, SurfaceVisDataPointers = surfaceVisPointers,
                    SModelVisData = modelVis, SurfaceVisData = surfVis,
                    SortedSurfIndexPointer = sorted, SortedSurfIndexAddress = order.Address, SortedSurfIndex = indices,
                    SModelInstsPointer = inst, SModelInsts = instances,
                    SurfacesPointer = surf, SurfacesAddress = geometry.Address, Surfaces = rows,
                    AuthoredSurfaceIndexByRuntimeSlot = Enumerable.Range(0, count).ToArray(),
                    SurfaceBoundsPointer = bounds, SurfaceBoundsAddress = limits.Address, SurfaceBounds = boxes,
                    SModelDrawInstsPointer = draw, SModelDrawInsts = draws,
                    SurfaceMaterialsPointer = materials, SurfaceMaterialsAddress = mats.Address, SurfaceMaterials = drawsBySurface,
                    SurfaceCastsSunShadowPointer = shadow, SurfaceCastsSunShadowAddress = shades.Address,
                    SurfaceCastsSunShadow = shades.Words(), UsageCount = usage
                };
            };
        }

        GfxSurface Surface(FastFileCursor row, int _)
        {
            var tris = new SrfTriangles
            {
                VertexLayerData = row.ReadInt32(), BaseVertex = row.ReadInt32(), MinVertexIndex = row.ReadUInt32(),
                VertexCount = row.ReadUInt16(), TriCount = row.ReadUInt16(), BaseIndex = row.ReadInt32()
            };
            var materialPointer = Alias<MaterialAsset>(row);
            return new GfxSurface
            {
                Triangles = tris, MaterialPointer = materialPointer, LightmapIndex = row.ReadByte(), ReflectionProbeIndex = row.ReadByte(),
                PrimaryLightIndex = row.ReadByte(), Flags = (GfxSurfaceFlags)row.ReadByte(), Material = Material(materialPointer)
            };
        }

        GfxStaticModelDrawInst Instance(FastFileCursor row, int _)
        {
            var pose = new GfxPackedPlacement
            {
                Origin = Floats(row), PackedAxis = [row.ReadUInt32(), row.ReadUInt32(), row.ReadUInt32()], Scale = row.ReadSingle()
            };
            var modelPointer = Alias<XModelAsset>(row);
            return new GfxStaticModelDrawInst
            {
                Placement = pose, ModelPointer = modelPointer, CullDist = row.ReadUInt16(), LightingHandle = row.ReadUInt16(),
                ReflectionProbeIndex = row.ReadByte(), PrimaryLightIndex = row.ReadByte(),
                Flags = (GfxStaticModelDrawInstFlags)row.ReadByte(), FirstMaterialSkinIndex = row.ReadByte(),
                GroundLighting = new GfxColor(row.ReadUInt32()), Model = owner!.models.LoadFromPointer(input, modelPointer.Untyped, db)
            };
        }

        GfxWorldDpvsDynamic Dynamic(int cells, uint[] words, uint[] clients,
            XPointer<uint[]>[] bits, XPointer<byte[]>[] masks)
        {
            int SizeOf(int group) => Size(words[group], $"dynEntClientWordCount[{group}]");
            var sets = Build<IReadOnlyList<uint>>(2, i =>
                Bits(bits[i], checked(SizeOf(i) * cells), $"dpvsDyn.dynEntCellBits[{i}]"));
            var data = new IReadOnlyList<byte>[6];
            // The stream alternates model and brush visibility for each view.
            for (int view = 0; view < 3; ++view)
            for (int group = 0; group < 2; ++group)
            {
                int slot = 3 * group + view;
                data[slot] = Payload(Take(masks[slot], SizeOf(group) << 5, 1, $"GfxWorld.dpvsDyn.dynEntVisData[{slot}]", 16, RUNTIME));
            }
            return new GfxWorldDpvsDynamic
            {
                DynEntClientWordCount = words, DynEntClientCount = clients, DynEntCellBitsPointers = bits,
                DynEntCellBits = sets, DynEntVisDataPointers = masks, DynEntVisData = data
            };
        }
    }
}
