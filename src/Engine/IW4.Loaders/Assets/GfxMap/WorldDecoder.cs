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

    internal static GfxLightGrid ReadLightGridPayloads(FastFileCursor cursor, GfxLightGrid header,
        DbLoadExecutionContext context) => new Reader(cursor, context).Grid(header);

    internal static IReadOnlyList<ushort> ReadUInt16ArrayAllowOffset(FastFileCursor cursor,
        XPointerReference pointer, int count, int alignment, DbLoadExecutionContext context, string memberName) =>
        new Reader(cursor, context).SharedIndices(pointer, count, alignment, memberName);

    static int Size(uint n, string field) => n <= int.MaxValue ? (int)n :
        throw new InvalidDataException($"{field} {n} exceeds supported managed count range.");

    static int Size(int n, string field) => n >= 0 ? n :
        throw new InvalidDataException($"{field} {n} is negative.");

    static void Finish(FastFileCursor c, int length, string type)
    {
        if (c.Offset != length)
            throw new InvalidDataException($"{type} consumed 0x{c.Offset:X} bytes instead of 0x{length:X}.");
    }

    static T[] Build<T>(int length, Func<int,T> make)
    {
        T[] result = new T[length];
        for (int index = 0; index < length; ++index) result[index] = make(index);
        return result;
    }

    static float[] Floats(FastFileCursor c, int n = 3)
    {
        var data = new float[n];
        foreach (ref float component in data.AsSpan()) component = c.ReadSingle();
        return data;
    }
    static Vec3 Vector(FastFileCursor c) => new() { X = c.ReadSingle(), Y = c.ReadSingle(), Z = c.ReadSingle() };
    static Bounds Box(FastFileCursor c) => new() { MidPoint = Vector(c), HalfSize = Vector(c) };

    readonly record struct Slice(byte[] Bytes, XBlockAddress Address, int Count)
    {
        public T[] Rows<T>(Func<FastFileCursor,int,T> read, string? addressedType = null)
        {
            var c = addressedType == null ? new FastFileCursor(Bytes) : new FastFileCursor(Bytes, Address);
            var result = new T[Count];
            for (int i = 0; i < Count; i++) result[i] = read(c, i);
            if (addressedType != null) Finish(c, Bytes.Length, addressedType + "[]");
            return result;
        }
        public ushort[] Shorts() => Rows(static (c,_) => c.ReadUInt16());
        public uint[] Words() => Rows(static (c,_) => c.ReadUInt32());
    }

    sealed class Reader(FastFileCursor input, DbLoadExecutionContext db, GfxWorldLoader? owner = null)
    {
        XPointer<T> Direct<T>(FastFileCursor c) => db.PointerReader.ReadPointer<T>(c, XPointerResolutionMode.Direct);
        XPointer<T> Alias<T>(FastFileCursor c) => db.PointerReader.ReadPointer<T>(c, XPointerResolutionMode.AliasCell);
        GfxImageAsset? Image(XPointer<GfxImageAsset> p) => owner!.images.LoadFromPointer(input, p.Untyped, db);
        MaterialAsset? Material(XPointer<MaterialAsset> p) => owner!.materials.LoadFromPointer(input, p.Untyped, db);

        Slice Inline(XPointerReference p, int n, int stride, string field, int alignment)
        {
            if (n < 0) throw new InvalidDataException($"{field} has negative count {n}.");
            switch (p.Type)
            {
                case PointerType.Null when n == 0: return new([], db.Blocks.CurrentAddress, 0);
                case PointerType.Null: throw new InvalidDataException($"{field} is null with non-zero count {n}.");
                case PointerType.Offset: throw new InvalidDataException($"{field} pointer 0x{p.Raw:X8} is packed, but the PS3 GfxWorld body proves inline child-array loading for this field.");
                case PointerType.Inline:
                case PointerType.Insert:
                    int bytes = checked(stride * n);
                    var patched = db.PointerReader.PatchInlinePointerCell(p, alignment);
                    var data = db.Blocks.Load(input, bytes, out XBlockAddress start);
                    if (patched != start)
                        throw new InvalidDataException($"{field} pointer patched to {patched}, but payload loaded at {start}.");
                    return new(data, patched, n);
                default: throw new InvalidDataException($"{field} pointer 0x{p.Raw:X8} is not inline/insert/null.");
            }
        }

        Slice Take<T>(XPointer<T> p, int count, int width, string field, int alignment = 4, XFileBlockType? block = null)
        {
            if (!block.HasValue) return Inline(p.Untyped, count, width, field, alignment);
            db.Blocks.Push(block.Value);
            try { return Inline(p.Untyped, count, width, field, alignment); }
            finally { db.Blocks.Pop(); }
        }

        uint[] Bits(XPointer<uint[]> p, int n, string field, int align = 4) =>
            Take(p, n, 4, "GfxWorld." + field, align, RUNTIME).Words();

        ushort[] Indices(XPointer<ushort[]> p, int n, string field) => Take(p, n, 2, field, 2).Shorts();

        public ushort[] SharedIndices(XPointerReference p, int n, int alignment, string field)
        {
            if (p.Type != PointerType.Offset) return Inline(p, n, 2, field, alignment).Shorts();
            int length = checked(2 * n);
            db.PointerReader.ValidateOffsetPointerRange<ushort[]>(p, length, field);
            if (p.PackedAddress is not XBlockAddress at)
                throw new InvalidDataException($"Offset pointer 0x{p.Raw:X8} has no packed address for {field}.");
            var source = new FastFileCursor(db.Blocks.ReadBytes(at, length), at);
            return Build(n, _ => source.ReadUInt16());
        }

        public GfxWorldAsset World(XBlockAddress expected)
        {
            int start = input.Offset;
            var bytes = db.Blocks.Load(input, GfxWorldAsset.SerializedSize, out XBlockAddress at);
            if (at != expected)
                throw new InvalidDataException($"GfxWorld pointer patched to {expected}, but root loaded at {at}.");

            // Read all root pointer cells before following any of them.
            var h = new FastFileCursor(bytes, at);
            XPointer<T> P<T>() => Direct<T>(h);
            var name = P<string>();
            var basename = P<string>();
            int planes = h.ReadInt32(), nodes = h.ReadInt32(), surfaces = h.ReadInt32();
            uint skyCount = h.ReadUInt32();
            var sky = P<GfxSky[]>();
            int sunIndex = h.ReadInt32(), lights = h.ReadInt32();
            int lit = h.ReadInt32(), decal = h.ReadInt32(), auto = h.ReadInt32(), distortion = h.ReadInt32();
            int cells = h.ReadInt32();
            var plane = P<DpvsPlane[]>();
            var node = P<ushort[]>();
            var scene = P<uint[]>();
            var counts = P<GfxCellTreeCount[]>();
            var tree = P<GfxAabbTree[]>();
            var cell = P<GfxCell[]>();
            var draw = Draw(h);
            var grid = new GfxLightGrid
            {
                HasLightRegionsRaw = h.ReadUInt32(), SunPrimaryLightIndex = h.ReadUInt32(),
                Mins = Build(3, _ => h.ReadUInt16()), Maxs = Build(3, _ => h.ReadUInt16()),
                RowAxis = (GfxLightGridHorizontalAxis)h.ReadUInt32(), ColAxis = (GfxLightGridHorizontalAxis)h.ReadUInt32(),
                RowDataStartPointer = P<ushort[]>(),
                RawRowDataSize = h.ReadUInt32(), RawRowDataPointer = P<byte[]>(),
                EntryCount = h.ReadUInt32(), EntriesPointer = P<GfxLightGridEntry[]>(),
                ColorCount = h.ReadUInt32(), ColorsPointer = P<GfxLightGridColors[]>()
            };
            int modelCount = h.ReadInt32();
            var brush = P<GfxBrushModel[]>();
            var mins = Floats(h);
            var maxs = Floats(h);
            uint checksum = h.ReadUInt32();
            int memoryCount = h.ReadInt32();
            var memory = P<MaterialMemory[]>();
            var sun = Sun(h);
            var matrix = Floats(h, 16);
            var outdoor = Alias<GfxImageAsset>(h);
            var caster = P<uint[]>();
            var caster2 = P<uint[]>();
            var dynModels = P<GfxSceneDynModel[]>();
            var dynBrushes = P<GfxSceneDynBrush[]>();
            var shadow = P<uint[]>();
            var vis0 = P<uint[]>();
            var vis1 = P<uint[]>();
            var forModel = P<byte[]>();
            var geom = P<GfxShadowGeometry[]>();
            var region = P<GfxLightRegion[]>();
            var dpvs = Static(h, surfaces);
            var wordCounts = Build(2, _ => h.ReadUInt32());
            var clients = Build(2, _ => h.ReadUInt32());
            var cellBits = Build(2, _ => P<uint[]>());
            var vis = Build(6, _ => P<byte[]>());
            uint vertexChecksum = h.ReadUInt32(), heroes = h.ReadUInt32();
            var hero = P<GfxHeroOnlyLight[]>();
            var fog = (FogTypesAllowed)h.ReadByte();
            var pad = h.ReadBytes(3);
            int capacity = h.ReadInt32();
            var a = P<byte[]>();
            var b = P<byte[]>();
            Finish(h, GfxWorldAsset.SerializedSize, "GfxWorld");

            byte[] Arena(XPointer<byte[]> ptr, string suffix) =>
                Take(ptr, checked(capacity + 4096), 1, "GfxWorld.fragmentProgramUploadArena" + suffix, 4096, VIRTUAL).Bytes;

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
                        (c,_) => new DpvsPlane(c.ReadSingle(), c.ReadSingle(), c.ReadSingle(), c.ReadSingle(), c.ReadByte(), c.ReadByte(), c.ReadUInt16())),
                    Nodes = Indices(node, nodes, "GfxWorld.dpvsPlanes.nodes"),
                    SceneEntCellBits = Bits(scene, cells << 9, "dpvsPlanes.sceneEntCellBits")
                };
                var sizes = Take(counts, cells, GfxCellTreeCount.SerializedSize, "GfxWorld.cellTreeCounts")
                    .Rows((c,_) => new GfxCellTreeCount(c.ReadUInt32()));
                var trees = Take(tree, cells, GfxCellTree.SerializedSize, "GfxWorld.cellTrees", 128)
                    .Rows((c,i) => Tree(c, i, sizes[i]), "GfxCellTree");
                var cellData = Take(cell, cells, GfxCell.SerializedSize, "GfxWorld.cells").Rows(Cell, "GfxCell");
                var drawing = draw();
                var lighting = Grid(grid);
                var models = Take(brush, modelCount, GfxBrushModel.SerializedSize, "GfxWorld.models").Rows((c,_) =>
                    new GfxBrushModel
                    {
                        WritableMins = Floats(c), WritableMaxs = Floats(c), BoundsMins = Floats(c), BoundsMaxs = Floats(c),
                        Radius = c.ReadSingle(), SurfaceCount = c.ReadUInt16(), StartSurfIndex = c.ReadUInt16()
                    });
                var usage = Take(memory, memoryCount, MaterialMemory.SerializedSize, "GfxWorld.materialMemory").Rows((c,_) =>
                {
                    var p = Alias<MaterialAsset>(c);
                    return new MaterialMemory { MaterialPointer = p, Memory = c.ReadInt32(), Material = Material(p) };
                }, "MaterialMemory");
                var flare = sun();
                var image = Image(outdoor);
                int words = checked(cells + 31) >> 5;
                var casts = Bits(caster, checked(cells * words), "cellCasterBits");
                var casts2 = Bits(caster2, words, "cellCasterBits2");
                int nm = Size(clients[0], "dynEntClientCount[0]"), nb = Size(clients[1], "dynEntClientCount[1]");
                var modelData = Take(dynModels, nm, GfxSceneDynModel.SerializedSize, "GfxWorld.sceneDynModels", 4, RUNTIME)
                    .Rows((c,_) => new GfxSceneDynModel(c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16()));
                var brushData = Take(dynBrushes, nb, GfxSceneDynBrush.SerializedSize, "GfxWorld.sceneDynBrushes", 4, RUNTIME)
                    .Rows((c,_) => new GfxSceneDynBrush(c.ReadUInt16(), c.ReadUInt16()));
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
                    SortKeyLitDecal = lit, SortKeyEffectDecal = decal, SortKeyEffectAuto = auto, SortKeyDistortion = distortion,
                    CellTreeCountsPointer = counts, CellTreeCounts = sizes, CellTreesPointer = tree, CellTrees = trees,
                    CellsPointer = cell, Cells = cellData, WorldDraw = drawing, LightGrid = lighting,
                    ModelCount = modelCount, ModelsPointer = brush, Models = models, Mins = mins, Maxs = maxs, Checksum = checksum,
                    MaterialMemoryCount = memoryCount, MaterialMemoryPointer = memory, MaterialMemory = usage,
                    Sun = flare, OutdoorLookupMatrix = matrix, OutdoorImagePointer = outdoor, OutdoorImage = image,
                    CellCasterBitsPointer = caster, CellCasterBits = casts, CellCasterBits2Pointer = caster2, CellCasterBits2 = casts2,
                    SceneDynModelPointer = dynModels, SceneDynModels = modelData, SceneDynBrushPointer = dynBrushes, SceneDynBrushes = brushData,
                    PrimaryLightEntityShadowVisPointer = shadow,
                    PrimaryLightEntityShadowVis = Bits(shadow, checked(other * 8192), "primaryLightEntityShadowVis"),
                    PrimaryLightDynEntShadowVis0Pointer = vis0,
                    PrimaryLightDynEntShadowVis0 = Bits(vis0, checked(other * nm), "primaryLightDynEntShadowVis0"),
                    PrimaryLightDynEntShadowVis1Pointer = vis1,
                    PrimaryLightDynEntShadowVis1 = Bits(vis1, checked(other * nb), "primaryLightDynEntShadowVis1"),
                    PrimaryLightForModelDynEntPointer = forModel,
                    PrimaryLightForModelDynEnt = Take(forModel, nm, 1, "GfxWorld.primaryLightForModelDynEnt", 1, RUNTIME).Bytes,
                    ShadowGeomPointer = geom, ShadowGeom = Take(geom, lights, GfxShadowGeometry.SerializedSize, "GfxWorld.shadowGeom")
                        .Rows(Shadow, "GfxShadowGeometry"),
                    LightRegionPointer = region, LightRegions = Take(region, lights, GfxLightRegion.SerializedSize, "GfxWorld.lightRegions")
                        .Rows(Region, "GfxLightRegion"),
                    Dpvs = dpvs(), DpvsDyn = Dynamic(cells, wordCounts, clients, cellBits, vis),
                    MapVertexChecksum = vertexChecksum, HeroOnlyLightCount = heroes, HeroOnlyLightsPointer = hero,
                    HeroOnlyLights = Take(hero, Size(heroes, "heroOnlyLightCount"), GfxHeroOnlyLight.SerializedSize, "GfxWorld.heroOnlyLights").Rows(Hero),
                    FogTypesAllowed = fog, Pad279To27B = pad, FragmentProgramUploadCapacity = capacity,
                    FragmentProgramUploadArenaAPointer = a, FragmentProgramUploadArenaA = Arena(a, "A"),
                    FragmentProgramUploadArenaBPointer = b, FragmentProgramUploadArenaB = Arena(b, "B")
                };
            }
            finally { db.Blocks.Pop(); }
        }

        GfxSky Sky(FastFileCursor c, int i)
        {
            int n = c.ReadInt32();
            var first = Direct<int[]>(c);
            var image = Alias<GfxImageAsset>(c);
            return new GfxSky
            {
                SkySurfCount = n, SkyStartSurfsPointer = first, SkyImagePointer = image, SkySamplerState = c.ReadInt32(),
                SkyStartSurfs = Take(first, n, 4, $"GfxWorld.skies[{i}].skyStartSurfs").Rows((s,_) => s.ReadInt32()),
                SkyImage = Image(image)
            };
        }

        GfxCellTree Tree(FastFileCursor c, int i, GfxCellTreeCount count)
        {
            var root = Direct<GfxAabbTree[]>(c);
            int n = Size(count.AabbTreeCount, $"cellTreeCounts[{i}].aabbTreeCount");
            string field = $"GfxWorld.cellTrees[{i}].aabbTrees";
            var trees = Take(root, n, GfxAabbTree.SerializedSize, field).Rows((r,j) =>
            {
                var bounds = Box(r);
                ushort children = r.ReadUInt16(), surfaces = r.ReadUInt16(), first = r.ReadUInt16(), models = r.ReadUInt16();
                var indices = Direct<ushort[]>(r);
                return new GfxAabbTree
                {
                    Bounds = bounds, ChildCount = children, SurfaceCount = surfaces, StartSurfIndex = first,
                    SModelIndexCount = models, SModelIndexesPointer = indices, ChildrenOffset = r.ReadInt32(),
                    SModelIndexes = SharedIndices(indices.Untyped, models, 2, $"{field}[{j}].smodelIndexes")
                };
            }, "GfxAabbTree");
            return new GfxCellTree { AabbTreesPointer = root, AabbTrees = trees };
        }

        GfxCell Cell(FastFileCursor c, int i)
        {
            var box = Box(c);
            int n = c.ReadInt32();
            var portal = Direct<GfxPortal[]>(c);
            byte count = c.ReadByte();
            var pad = c.ReadBytes(3);
            var probes = Direct<byte[]>(c);
            string name = $"GfxWorld.cells[{i}]";
            return new GfxCell
            {
                Bounds = box, PortalCount = n, PortalsPointer = portal,
                ReflectionProbeCount = count, Pad21 = pad, ReflectionProbesPointer = probes,
                Portals = Take(portal, n, GfxPortal.SerializedSize, name + ".portals")
                    .Rows((r,j) => Portal(r, $"{name}.portals[{j}].vertices"), "GfxPortal"),
                ReflectionProbes = Take(probes, count, 1, name + ".reflectionProbes", 1).Bytes
            };
        }

        GfxPortal Portal(FastFileCursor c, string field)
        {
            byte queued = c.ReadByte(), ancestor = c.ReadByte(), depth = c.ReadByte(), points = c.ReadByte();
            int hull = c.ReadInt32(), parent = c.ReadInt32();
            var plane = new GfxPortalPlane(c.ReadSingle(), c.ReadSingle(), c.ReadSingle(), c.ReadSingle());
            var vertices = Direct<GfxPortalVertex[]>(c);
            ushort cell = c.ReadUInt16();
            byte n = c.ReadByte();
            return new GfxPortal
            {
                IsQueued = queued != 0, IsAncestor = ancestor != 0, RecursionDepth = depth, HullPointCount = points,
                HullPointsRuntimePointer = hull, QueuedParentRuntimePointer = parent, Plane = plane, VerticesPointer = vertices,
                CellIndex = cell, VertexCount = n, Pad23 = c.ReadByte(), HullAxis = Floats(c, 6),
                Vertices = Take(vertices, n, GfxPortalVertex.SerializedSize, field)
                    .Rows((v,_) => new GfxPortalVertex(v.ReadSingle(), v.ReadSingle(), v.ReadSingle()))
            };
        }

        Func<GfxWorldDraw> Draw(FastFileCursor h)
        {
            var start = h.AddressAt(h.Offset);
            uint count = h.ReadUInt32();
            var images = Direct<GfxImageAsset[]>(h);
            var origins = Direct<GfxReflectionProbe[]>(h);
            var textures = Direct<GfxTexture[]>(h);
            int maps = h.ReadInt32();
            var lightmaps = Direct<GfxLightmapArray[]>(h);
            var primary = Direct<GfxTexture[]>(h);
            var secondary = Direct<GfxTexture[]>(h);
            var override1 = Alias<GfxImageAsset>(h);
            var override2 = Alias<GfxImageAsset>(h);
            uint vertices = h.ReadUInt32();
            var vertex = Direct<byte[]>(h);
            int vb = h.ReadInt32(), vbOffset = h.ReadInt32();
            uint layers = h.ReadUInt32();
            var layer = Direct<byte[]>(h);
            int lb = h.ReadInt32(), lbOffset = h.ReadInt32(), indices = h.ReadInt32();
            var index = Direct<ushort[]>(h);
            int raw = h.ReadInt32();

            IReadOnlyList<GfxTexture> Textures(XPointer<GfxTexture[]> p, int n, string field, out XBlockAddress? address)
            {
                int size = GfxTexture.SerializedSize;
                var slice = Take(p, n, size, "GfxWorldDraw." + field, 4, RUNTIME);
                address = p.Untyped.Type == PointerType.Null ? null : slice.Address;
                return Array.AsReadOnly(Build(n, i => GfxTextureCodec.Decode(slice.Bytes.AsSpan(size * i, size))));
            }

            return () =>
            {
                int n = Size(count, "reflectionProbeCount");
                var table = Take(images, n, 4, "GfxWorldDraw.reflectionProbes");
                var aliases = new XPointer<GfxImageAsset>[n];
                var probes = table.Rows((c,i) => Image(aliases[i] = Alias<GfxImageAsset>(c)), "GfxWorldDraw.reflectionProbes");
                var positions = Take(origins, n, GfxReflectionProbe.SerializedSize, "GfxWorldDraw.reflectionProbeOrigins")
                    .Rows((c,_) => new GfxReflectionProbe(c.ReadSingle(), c.ReadSingle(), c.ReadSingle()));
                var reflection = Textures(textures, n, "reflectionProbeTextures", out var reflectionAt);
                var mapsData = Take(lightmaps, maps, GfxLightmapArray.SerializedSize, "GfxWorldDraw.lightmaps").Rows((c,_) =>
                {
                    var a = Alias<GfxImageAsset>(c);
                    var b = Alias<GfxImageAsset>(c);
                    return new GfxLightmapArray { PrimaryPointer = a, SecondaryPointer = b, Primary = Image(a), Secondary = Image(b) };
                }, "GfxLightmapArray");
                var first = Textures(primary, maps, "lightmapPrimaryTextures", out var firstAt);
                var second = Textures(secondary, maps, "lightmapSecondaryTextures", out var secondAt);
                var aImage = Image(override1);
                var bImage = Image(override2);
                var v = Take(vertex, checked(Size(vertices, "vertexCount") * 16), 1, "GfxWorldDraw.vertexData.vertices", 16);
                var l = Take(layer, Size(layers, "vertexLayerDataSize"), 1, "GfxWorldDraw.vertexLayerData.data", 1, PHYSICAL);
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
                        WorldVbHandle = vb, WorldVbOffset = vbOffset, VerticesPointer = vertex,
                        PackedVertices = v.Bytes, VerticesAddress = v.Count > 0 ? v.Address : null
                    },
                    VertexLayerDataSize = layers, VertexLayerData = new GfxWorldVertexLayerData
                    {
                        LayerVbHandle = lb, LayerVbOffset = lbOffset, DataPointer = layer,
                        PackedLayerData = l.Bytes, DataAddress = l.Count > 0 ? l.Address : null
                    },
                    IndexCount = indices, IndicesPointer = index, IndexBufferRaw = raw,
                    Indices = Indices(index, indices, "GfxWorldDraw.indices")
                };
            };
        }

        public GfxLightGrid Grid(GfxLightGrid g)
        {
            if (g.Mins.Count < 3 || g.Maxs.Count < 3)
                throw new InvalidDataException("GfxLightGrid mins/maxs were not parsed.");
            var x = GfxLightGridHorizontalAxis.X;
            var y = GfxLightGridHorizontalAxis.Y;
            if (!(g.RowAxis == x && g.ColAxis == y || g.RowAxis == y && g.ColAxis == x))
                throw new InvalidDataException($"GfxLightGrid has invalid horizontal axes {g.RowAxis}/{g.ColAxis}.");
            int axis = (int)g.RowAxis;
            int rows = checked(1 + g.Maxs[axis] - g.Mins[axis]);
            return new GfxLightGrid
            {
                HasLightRegionsRaw = g.HasLightRegionsRaw, SunPrimaryLightIndex = g.SunPrimaryLightIndex,
                Mins = g.Mins, Maxs = g.Maxs, RowAxis = g.RowAxis, ColAxis = g.ColAxis,
                RowDataStartPointer = g.RowDataStartPointer,
                RowDataStart = Indices(g.RowDataStartPointer, rows, "GfxLightGrid.rowDataStart"),
                RawRowDataSize = g.RawRowDataSize, RawRowDataPointer = g.RawRowDataPointer,
                RawRowData = Take(g.RawRowDataPointer, Size(g.RawRowDataSize, "rawRowDataSize"), 1, "GfxLightGrid.rawRowData", 1).Bytes,
                EntryCount = g.EntryCount, EntriesPointer = g.EntriesPointer,
                Entries = Take(g.EntriesPointer, Size(g.EntryCount, "entryCount"), GfxLightGridEntry.SerializedSize, "GfxLightGrid.entries")
                    .Rows((c,_) => new GfxLightGridEntry(c.ReadUInt16(), c.ReadByte(), c.ReadByte())),
                ColorCount = g.ColorCount, ColorsPointer = g.ColorsPointer,
                Colors = Take(g.ColorsPointer, Size(g.ColorCount, "colorCount"), GfxLightGridColors.SerializedSize, "GfxLightGrid.colors")
                    .Rows((c,_) => new GfxLightGridColors(c.ReadBytes(GfxLightGridColors.SerializedSize)))
            };
        }

        Func<Sunflare> Sun(FastFileCursor c)
        {
            uint valid = c.ReadUInt32();
            var sprite = Alias<MaterialAsset>(c);
            var flare = Alias<MaterialAsset>(c);
            float size = c.ReadSingle(), min = c.ReadSingle(), minDot = c.ReadSingle();
            float max = c.ReadSingle(), maxDot = c.ReadSingle(), alpha = c.ReadSingle();
            int fadeIn = c.ReadInt32(), fadeOut = c.ReadInt32();
            float blindMin = c.ReadSingle(), blindMax = c.ReadSingle(), dark = c.ReadSingle();
            int blindIn = c.ReadInt32(), blindOut = c.ReadInt32();
            float glareMin = c.ReadSingle(), glareMax = c.ReadSingle(), light = c.ReadSingle();
            int glareIn = c.ReadInt32(), glareOut = c.ReadInt32();
            var pos = Floats(c);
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

        GfxShadowGeometry Shadow(FastFileCursor c, int i)
        {
            ushort surfaces = c.ReadUInt16(), models = c.ReadUInt16();
            var sorted = Direct<ushort[]>(c);
            var smodel = Direct<ushort[]>(c);
            return new GfxShadowGeometry
            {
                SurfaceCount = surfaces, SModelCount = models, SortedSurfIndexPointer = sorted, SModelIndexPointer = smodel,
                SortedSurfIndex = Indices(sorted, surfaces, $"GfxWorld.shadowGeom[{i}].sortedSurfIndex"),
                SModelIndex = Indices(smodel, models, $"GfxWorld.shadowGeom[{i}].smodelIndex")
            };
        }

        GfxLightRegion Region(FastFileCursor c, int i)
        {
            int count = c.ReadInt32();
            var p = Direct<GfxLightRegionHull[]>(c);
            string path = $"GfxWorld.lightRegions[{i}].hulls";
            var hulls = Take(p, count, GfxLightRegionHull.SerializedSize, path).Rows((r,j) =>
            {
                var mid = Floats(r, 9);
                var half = Floats(r, 9);
                uint n = r.ReadUInt32();
                var axes = Direct<GfxLightRegionAxis[]>(r);
                return new GfxLightRegionHull
                {
                    KdopMidPoint = mid, KdopHalfSize = half, AxisCount = n, AxesPointer = axes,
                    Axes = Take(axes, Size(n, $"{path}[{j}].axisCount"), GfxLightRegionAxis.SerializedSize, $"{path}[{j}].axes")
                        .Rows((a,_) => new GfxLightRegionAxis { Dir = Floats(a), MidPoint = a.ReadSingle(), HalfSize = a.ReadSingle() })
                };
            }, "GfxLightRegionHull");
            return new GfxLightRegion { HullCount = count, HullsPointer = p, Hulls = hulls };
        }

        static GfxHeroOnlyLight Hero(FastFileCursor c, int _) => new()
        {
            Type = (GfxHeroOnlyLightType)c.ReadByte(), Reserved01To03 = c.ReadBytes(3),
            Color = Vector(c), Direction = Vector(c), Origin = Vector(c),
            Radius = c.ReadSingle(), CosHalfFovOuter = c.ReadSingle(), CosHalfFovInner = c.ReadSingle(), Exponent = c.ReadInt32()
        };

        Func<GfxWorldDpvsStatic> Static(FastFileCursor h, int count)
        {
            uint models = h.ReadUInt32(), surfaces = h.ReadUInt32(), begin = h.ReadUInt32(), end = h.ReadUInt32();
            var sizes = Build(8, _ => h.ReadUInt32());
            var mv = Build(3, _ => Direct<uint[]>(h));
            var sv = Build(3, _ => Direct<uint[]>(h));
            var sorted = Direct<ushort[]>(h);
            var inst = Direct<GfxStaticModelInst[]>(h);
            var surf = Direct<GfxSurface[]>(h);
            var bounds = Direct<GfxSurfaceBounds[]>(h);
            var draw = Direct<GfxStaticModelDrawInst[]>(h);
            var materials = Direct<GfxMapDrawSurf[]>(h);
            var shadow = Direct<uint[]>(h);
            uint usage = h.ReadUInt32();

            return () =>
            {
                int m = Size(models, "smodelCount"), s = Size(surfaces, "staticSurfaceCount");
                int mWords = Size(sizes[6], "smodelVisDataCount"), sWords = Size(sizes[7], "surfaceVisDataCount");
                var modelVis = Build<IReadOnlyList<uint>>(3, i => Bits(mv[i], mWords, $"dpvs.smodelVisData[{i}]", 128));
                var surfVis = Build<IReadOnlyList<uint>>(3, i => Bits(sv[i], sWords, $"dpvs.surfaceVisData[{i}]", 128));
                var order = Take(sorted, s, 2, "GfxWorld.dpvs.sortedSurfIndex", 2);
                var indices = order.Shorts();
                var instances = Take(inst, m, GfxStaticModelInst.SerializedSize, "GfxWorld.dpvs.smodelInsts")
                    .Rows((c,_) => new GfxStaticModelInst { Bounds = Box(c), LightingOrigin = Vector(c) });
                var geometry = Take(surf, count, GfxSurface.SerializedSize, "GfxWorld.dpvs.surfaces");
                var rows = geometry.Rows(Surface, "GfxSurface");
                var limits = Take(bounds, count, GfxSurfaceBounds.SerializedSize, "GfxWorld.dpvs.surfaceBounds");
                var boxes = limits.Rows((c,_) => new GfxSurfaceBounds
                {
                    Bounds = Box(c), MipRadius = c.ReadUInt16(),
                    InvHighMipRadius = c.ReadBytes(GfxSurfaceBounds.LayerSlotCount), TailPadding = c.ReadByte()
                });
                var draws = Take(draw, m, GfxStaticModelDrawInst.SerializedSize, "GfxWorld.dpvs.smodelDrawInsts")
                    .Rows(Instance, "GfxStaticModelDrawInst");
                var mats = Take(materials, count, GfxMapDrawSurf.SerializedSize, "GfxWorld.dpvs.surfaceMaterials", 8, RUNTIME);
                var drawsBySurface = mats.Rows((c,_) => new GfxMapDrawSurf(c.ReadUInt64()));
                var shades = Take(shadow, sWords, 4, "GfxWorld.dpvs.surfaceCastsSunShadow", 128, RUNTIME);
                return new GfxWorldDpvsStatic
                {
                    SModelCount = models, StaticSurfaceCount = surfaces, LitSurfsBegin = begin, LitSurfsEnd = end,
                    VisibilityCounts = sizes, SModelVisDataPointers = mv, SurfaceVisDataPointers = sv,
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

        GfxSurface Surface(FastFileCursor c, int _)
        {
            var tris = new SrfTriangles
            {
                VertexLayerData = c.ReadInt32(), BaseVertex = c.ReadInt32(), MinVertexIndex = c.ReadUInt32(),
                VertexCount = c.ReadUInt16(), TriCount = c.ReadUInt16(), BaseIndex = c.ReadInt32()
            };
            var p = Alias<MaterialAsset>(c);
            return new GfxSurface
            {
                Triangles = tris, MaterialPointer = p, LightmapIndex = c.ReadByte(), ReflectionProbeIndex = c.ReadByte(),
                PrimaryLightIndex = c.ReadByte(), Flags = (GfxSurfaceFlags)c.ReadByte(), Material = Material(p)
            };
        }

        GfxStaticModelDrawInst Instance(FastFileCursor c, int _)
        {
            var pose = new GfxPackedPlacement
            {
                Origin = Floats(c), PackedAxis = [c.ReadUInt32(), c.ReadUInt32(), c.ReadUInt32()], Scale = c.ReadSingle()
            };
            var p = Alias<XModelAsset>(c);
            return new GfxStaticModelDrawInst
            {
                Placement = pose, ModelPointer = p, CullDist = c.ReadUInt16(), LightingHandle = c.ReadUInt16(),
                ReflectionProbeIndex = c.ReadByte(), PrimaryLightIndex = c.ReadByte(),
                Flags = (GfxStaticModelDrawInstFlags)c.ReadByte(), FirstMaterialSkinIndex = c.ReadByte(),
                GroundLighting = new GfxColor(c.ReadUInt32()), Model = owner!.models.LoadFromPointer(input, p.Untyped, db)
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
                data[slot] = Take(masks[slot], SizeOf(group) << 5, 1, $"GfxWorld.dpvsDyn.dynEntVisData[{slot}]", 16, RUNTIME).Bytes;
            }
            return new GfxWorldDpvsDynamic
            {
                DynEntClientWordCount = words, DynEntClientCount = clients, DynEntCellBitsPointers = bits,
                DynEntCellBits = sets, DynEntVisDataPointers = masks, DynEntVisData = data
            };
        }
    }
}
