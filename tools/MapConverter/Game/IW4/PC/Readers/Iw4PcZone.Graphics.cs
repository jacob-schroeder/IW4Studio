using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Codecs.GfxMap;
using IW4.Game.Math;
using IW4.Game.Pointers;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private const int PcGfxWorldSize = 0x274;
    private byte[] pcWorldExtraLayers = [];

    private float[] Floats(int p, int count)
    {
        var result = new float[count];
        for (int i = 0; i < count; i++) result[i] = F32(p + i * 4);
        return result;
    }

    private ushort[] Shorts(int field, int count, int alignment = 2, int block = 3)
    {
        int p = ArrayAt(field, count, 2, alignment, block);
        var result = new ushort[count];
        if (p != 0) for (int i = 0; i < count; i++) result[i] = U16(p + i * 2);
        return result;
    }

    private byte[] Raw(int field, int count, int alignment = 1, int block = 3)
    {
        int p = ArrayAt(field, count, 1, alignment, block);
        return p == 0 ? [] : Bytes(p, count).ToArray();
    }

    private int[] Ints(int field, int count)
    {
        int p = ArrayAt(field, count, 4);
        var result = new int[count];
        if (p != 0) for (int i = 0; i < count; i++) result[i] = I32(p + i * 4);
        return result;
    }

    private GfxWorldAsset ReadGfxWorld(int p)
    {
        int cellCount = I32(p + 0x34);
        int planeCount = I32(p + 8), nodeCount = I32(p + 12), surfaceCount = I32(p + 16);
        int skyCount = I32(p + 20), modelCount = I32(p + 0xd0), materialCount = I32(p + 0xf4);
        int lightCount = I32(p + 0x20), smodelCount = I32(p + 0x1c8);
        string? name = String(p), baseName = String(p + 4);
        int skiesAt = ArrayAt(p + 0x18, skyCount, 16);
        var skies = new GfxSky[skyCount];
        for (int i = 0; i < skyCount; i++)
        {
            int s = skiesAt + i * 16;
            int n = I32(s);
            skies[i] = new GfxSky { SkySurfCount = n, SkyStartSurfs = Ints(s + 4, n), SkyImage = Image(s + 8), SkySamplerState = B(s + 12) << 24 };
        }
        int planesAt = ArrayAt(p + 0x38, planeCount, 20);
        var planes = new DpvsPlane[planeCount];
        for (int i = 0; i < planeCount; i++)
        {
            int o = planesAt + i * 20;
            planes[i] = new DpvsPlane(F32(o), F32(o + 4), F32(o + 8), F32(o + 12), B(o + 16), B(o + 17), U16(o + 18));
        }
        ushort[] nodes = Shorts(p + 0x3c, nodeCount);
        Runtime(p + 0x40, checked(cellCount * 0x800));
        var dpvsPlanes = new GfxWorldDpvsPlanes { CellCount = cellCount, Planes = planes, Nodes = nodes };
        int countsAt = ArrayAt(p + 0x44, cellCount, 4);
        var counts = new GfxCellTreeCount[cellCount];
        for (int i = 0; i < cellCount; i++) counts[i] = new GfxCellTreeCount(U32(countsAt + i * 4));
        int treesAt = ArrayAt(p + 0x48, cellCount, 4, 128);
        var trees = new GfxCellTree[cellCount];
        for (int i = 0; i < cellCount; i++)
        {
            int n = checked((int)counts[i].AabbTreeCount);
            int a = ArrayAt(treesAt + i * 4, n, 44);
            var rows = new GfxAabbTree[n];
            for (int j = 0; j < n; j++)
            {
                int t = a + j * 44;
                ushort modelIndexes = U16(t + 34);
                rows[j] = new GfxAabbTree
                {
                    Bounds = BoundsAt(t), ChildCount = U16(t + 24), SurfaceCount = U16(t + 26),
                    StartSurfIndex = U16(t + 28), SModelIndexCount = modelIndexes,
                    SModelIndexes = Shorts(t + 36, modelIndexes),
                    ChildrenOffset = ConvertPcAabbChildOffset(I32(t + 40))
                };
            }
            trees[i] = new GfxCellTree { AabbTrees = rows };
        }
        int cellsAt = ArrayAt(p + 0x4c, cellCount, 40);
        var cells = new GfxCell[cellCount];
        for (int i = 0; i < cellCount; i++)
        {
            int c = cellsAt + i * 40, portalCount = I32(c + 24);
            int portalsAt = ArrayAt(c + 28, portalCount, 60);
            var portals = new GfxPortal[portalCount];
            for (int j = 0; j < portalCount; j++)
            {
                int r = portalsAt + j * 60, vertexCount = B(r + 34);
                int verticesAt = ArrayAt(r + 28, vertexCount, 12);
                var vertices = new GfxPortalVertex[vertexCount];
                for (int k = 0; k < vertexCount; k++) vertices[k] = new GfxPortalVertex(F32(verticesAt + k * 12), F32(verticesAt + k * 12 + 4), F32(verticesAt + k * 12 + 8));
                portals[j] = new GfxPortal
                {
                    Plane = new GfxPortalPlane(F32(r + 12), F32(r + 16), F32(r + 20), F32(r + 24)),
                    Vertices = vertices, CellIndex = U16(r + 32), VertexCount = (byte)vertexCount,
                    HullAxis = Floats(r + 36, 6)
                };
            }
            int probeCount = B(c + 32);
            cells[i] = new GfxCell
            {
                Bounds = BoundsAt(c), PortalCount = portalCount, Portals = portals,
                ReflectionProbeCount = (byte)probeCount, Pad21 = Bytes(c + 33, 3).ToArray(),
                ReflectionProbes = Raw(c + 36, probeCount)
            };
        }
        GfxWorldDraw draw = ReadPcWorldDraw(p + 0x50);
        GfxLightGrid grid = ReadPcLightGrid(p + 0x98);
        int modelsAt = ArrayAt(p + 0xd4, modelCount, 60);
        var models = new GfxBrushModel[modelCount];
        for (int i = 0; i < modelCount; i++)
        {
            int m = modelsAt + i * 60;
            models[i] = new GfxBrushModel
            {
                WritableMins = Floats(m, 3), WritableMaxs = Floats(m + 12, 3), BoundsMins = Floats(m + 24, 3),
                BoundsMaxs = Floats(m + 36, 3), Radius = F32(m + 48), SurfaceCount = U16(m + 52),
                StartSurfIndex = U16(m + 54)
            };
        }
        int memoryAt = ArrayAt(p + 0xf8, materialCount, 8);
        var memory = new MaterialMemory[materialCount];
        for (int i = 0; i < materialCount; i++) memory[i] = new MaterialMemory { Material = Material(memoryAt + i * 8), Memory = I32(memoryAt + i * 8 + 4) };
        Sunflare sun = ReadPcSun(p + 0xfc);
        var matrix = Floats(p + 0x15c, 16);
        var outdoor = Image(p + 0x19c);
        Runtime(p + 0x1a0, checked(cellCount * ((cellCount + 31) / 32) * 4));
        Runtime(p + 0x1a4, checked(((cellCount + 31) / 32) * 4));
        int dynModelCount = I32(p + 0x23c), dynBrushCount = I32(p + 0x240);
        Runtime(p + 0x1a8, checked(dynModelCount * 6));
        Runtime(p + 0x1ac, checked(dynBrushCount * 4));
        int nonSun = System.Math.Max(0, lightCount - I32(p + 0x1c) - 1);
        Runtime(p + 0x1b0, checked(nonSun * 0x2000 * 4));
        Runtime(p + 0x1b4, checked(nonSun * dynModelCount * 4));
        Runtime(p + 0x1b8, checked(nonSun * dynBrushCount * 4));
        Runtime(p + 0x1bc, dynModelCount);
        GfxShadowGeometry[] shadows = ReadPcShadows(p + 0x1c0, lightCount);
        GfxLightRegion[] regions = ReadPcRegions(p + 0x1c4, lightCount);
        GfxWorldDpvsStatic dpvs = ReadPcDpvs(p + 0x1c8, surfaceCount, smodelCount, draw, out byte[] convertedLayers);
        draw = DrawWithLayers(draw, convertedLayers);
        GfxWorldDpvsDynamic dynamic = ReadPcDpvsDynamic(p + 0x234, cellCount);
        int heroCount = I32(p + 0x268), heroAt = ArrayAt(p + 0x26c, heroCount, 56);
        var heroes = new GfxHeroOnlyLight[heroCount];
        for (int i = 0; i < heroCount; i++)
        {
            int h = heroAt + i * 56;
            heroes[i] = new GfxHeroOnlyLight
            {
                Type = (GfxHeroOnlyLightType)B(h), Color = Vec(h + 4), Direction = Vec(h + 16),
                Origin = Vec(h + 28), Radius = F32(h + 40), CosHalfFovOuter = F32(h + 44),
                CosHalfFovInner = F32(h + 48), Exponent = I32(h + 52)
            };
        }
        return new GfxWorldAsset
        {
            Name = name, BaseName = baseName, PlaneCount = planeCount, NodeCount = nodeCount,
            SurfaceCount = surfaceCount, SkyCount = (uint)skyCount, Skies = skies,
            SunPrimaryLightIndex = I32(p + 0x1c), PrimaryLightCount = lightCount, SortKeyLitDecal = I32(p + 0x24),
            SortKeyEffectDecal = I32(p + 0x28), SortKeyEffectAuto = I32(p + 0x2c),
            SortKeyDistortion = I32(p + 0x30), DpvsPlanes = dpvsPlanes, CellTreeCounts = counts,
            CellTrees = trees, Cells = cells, WorldDraw = draw, LightGrid = grid, ModelCount = modelCount,
            Models = models, Mins = Floats(p + 0xd8, 3), Maxs = Floats(p + 0xe4, 3), Checksum = U32(p + 0xf0),
            MaterialMemoryCount = materialCount, MaterialMemory = memory, Sun = sun, OutdoorLookupMatrix = matrix,
            OutdoorImage = outdoor, ShadowGeom = shadows, LightRegions = regions, Dpvs = dpvs, DpvsDyn = dynamic,
            MapVertexChecksum = U32(p + 0x264), HeroOnlyLightCount = (uint)heroCount, HeroOnlyLights = heroes,
            FogTypesAllowed = (FogTypesAllowed)B(p + 0x270),
            FragmentProgramUploadCapacity = PS3.Conversion.Ps3MapPackage.FragmentProgramUploadCapacity
        };
    }

    private static int ConvertPcAabbChildOffset(int sourceOffset)
    {
        if (sourceOffset % 44 != 0)
            throw new InvalidDataException($"A PC world AABB child offset {sourceOffset} does not address a tree row.");
        return checked(sourceOffset / 44 * GfxAabbTree.SerializedSize);
    }

    private GfxWorldDraw ReadPcWorldDraw(int d)
    {
        int probeCount = I32(d), imagesAt = ArrayAt(d + 4, probeCount, 4);
        var probeImages = new GfxImageAsset?[probeCount];
        var probePointers = new XPointer<GfxImageAsset>[probeCount];
        for (int i = 0; i < probeCount; i++) probeImages[i] = Image(imagesAt + i * 4);
        int originsAt = ArrayAt(d + 8, probeCount, 12);
        var origins = new GfxReflectionProbe[probeCount];
        for (int i = 0; i < probeCount; i++) origins[i] = new GfxReflectionProbe(F32(originsAt + i * 12), F32(originsAt + i * 12 + 4), F32(originsAt + i * 12 + 8));
        Runtime(d + 12, checked(probeCount * 4));
        int lightmapCount = I32(d + 16), mapsAt = ArrayAt(d + 20, lightmapCount, 8);
        var maps = new GfxLightmapArray[lightmapCount];
        for (int i = 0; i < lightmapCount; i++) maps[i] = new GfxLightmapArray { Primary = Image(mapsAt + i * 8), Secondary = Image(mapsAt + i * 8 + 4) };
        Runtime(d + 24, checked(lightmapCount * 4));
        Runtime(d + 28, checked(lightmapCount * 4));
        var overridePrimary = Image(d + 32);
        var overrideSecondary = Image(d + 36);
        int vertexCount = I32(d + 40), verticesAt = ArrayAt(d + 44, vertexCount, 44);
        var positions = new byte[checked(vertexCount * WorldVertexCodec.PositionStride)];
        var layers = new byte[checked(vertexCount * WorldVertexCodec.LayerStride)];
        for (int i = 0; i < vertexCount; i++)
        {
            int v = verticesAt + i * 44;
            Vec3 normal = PcNormal(v + 36), tangent = PcNormal(v + 40);
            float sign = F32(v + 12);
            Vec3 binormal = new()
            {
                X = (normal.Y * tangent.Z - normal.Z * tangent.Y) * sign,
                Y = (normal.Z * tangent.X - normal.X * tangent.Z) * sign,
                Z = (normal.X * tangent.Y - normal.Y * tangent.X) * sign
            };
            WorldVertexCodec.WriteVertex(
                positions.AsSpan(i * 16, 16), layers.AsSpan(i * 28, 28),
                Vec(v), normal, tangent, binormal,
                B(v + 18), B(v + 17), B(v + 16), B(v + 19),
                F32(v + 20), F32(v + 24), F32(v + 28), F32(v + 32));
        }
        Runtime(d + 48, 0);
        int sourceLayerSize = I32(d + 52);
        pcWorldExtraLayers = Raw(d + 56, sourceLayerSize);
        Runtime(d + 60, 0);
        int indexCount = I32(d + 64);
        ushort[] indices = Shorts(d + 68, indexCount);
        return new GfxWorldDraw
        {
            ReflectionProbeCount = (uint)probeCount, ReflectionProbeImagePointers = probePointers,
            ReflectionProbeImages = probeImages, ReflectionProbeOrigins = origins, LightmapCount = lightmapCount,
            Lightmaps = maps, LightmapOverridePrimary = overridePrimary,
            LightmapOverrideSecondary = overrideSecondary, VertexCount = (uint)vertexCount,
            VertexData = new GfxWorldVertexData { PackedVertices = positions },
            VertexLayerDataSize = (uint)layers.Length,
            VertexLayerData = new GfxWorldVertexLayerData { PackedLayerData = layers }, IndexCount = indexCount,
            Indices = indices
        };
    }

    private GfxLightGrid ReadPcLightGrid(int g)
    {
        ushort[] mins = [U16(g + 8), U16(g + 10), U16(g + 12)];
        ushort[] maxs = [U16(g + 14), U16(g + 16), U16(g + 18)];
        int rowAxis = I32(g + 20);
        if ((uint)rowAxis > 1 || maxs[rowAxis] < mins[rowAxis])
            throw new InvalidDataException("Invalid IW4 PC light-grid row bounds.");
        int rowCount = maxs[rowAxis] - mins[rowAxis] + 1;
        ushort[] rowStarts = Shorts(g + 28, rowCount);
        int rawSize = I32(g + 32);
        byte[] rawRows = Raw(g + 36, rawSize);
        int entryCount = I32(g + 40), entriesAt = ArrayAt(g + 44, entryCount, 4);
        // Each packed row starts with four shorts and a 32-bit entry index.
        if (entryCount > 0)
            rawRows = D3dbspLightingCodec.DecodeLightGridRows(rawRows, rowStarts, entryCount);
        var entries = new GfxLightGridEntry[entryCount];
        for (int i = 0; i < entryCount; i++) entries[i] = new GfxLightGridEntry(U16(entriesAt + i * 4), B(entriesAt + i * 4 + 2), B(entriesAt + i * 4 + 3));
        int colorCount = I32(g + 48), colorsAt = ArrayAt(g + 52, colorCount, 168);
        var colors = new GfxLightGridColors[colorCount];
        for (int i = 0; i < colorCount; i++) colors[i] = new GfxLightGridColors(Bytes(colorsAt + i * 168, 168).ToArray());
        return new GfxLightGrid
        {
            HasLightRegionsRaw = GfxLightGrid.EncodeHasLightRegions(B(g) != 0), SunPrimaryLightIndex = U32(g + 4),
            Mins = mins, Maxs = maxs, RowAxis = (GfxLightGridHorizontalAxis)rowAxis,
            ColAxis = (GfxLightGridHorizontalAxis)I32(g + 24), RowDataStart = rowStarts,
            RawRowDataSize = (uint)rawSize, RawRowData = rawRows, EntryCount = (uint)entryCount,
            Entries = entries, ColorCount = (uint)colorCount, Colors = colors
        };
    }

    private Sunflare ReadPcSun(int s) => new()
    {
        HasValidDataRaw = B(s) == 0 ? 0u : 0x01000000u,
        SpriteMaterial = Material(s + 4), FlareMaterial = Material(s + 8),
        SpriteSize = F32(s + 12), FlareMinSize = F32(s + 16), FlareMinDot = F32(s + 20),
        FlareMaxSize = F32(s + 24), FlareMaxDot = F32(s + 28), FlareMaxAlpha = F32(s + 32),
        FlareFadeInTime = I32(s + 36), FlareFadeOutTime = I32(s + 40),
        BlindMinDot = F32(s + 44), BlindMaxDot = F32(s + 48), BlindMaxDarken = F32(s + 52),
        BlindFadeInTime = I32(s + 56), BlindFadeOutTime = I32(s + 60),
        GlareMinDot = F32(s + 64), GlareMaxDot = F32(s + 68), GlareMaxLighten = F32(s + 72),
        GlareFadeInTime = I32(s + 76), GlareFadeOutTime = I32(s + 80), SunFxPosition = Floats(s + 84, 3)
    };

    private GfxShadowGeometry[] ReadPcShadows(int field, int count)
    {
        int at = ArrayAt(field, count, 12);
        var rows = new GfxShadowGeometry[count];
        for (int i = 0; i < count; i++)
        {
            int r = at + i * 12;
            ushort surfaces = U16(r), models = U16(r + 2);
            rows[i] = new GfxShadowGeometry
            {
                SurfaceCount = surfaces, SModelCount = models, SortedSurfIndex = Shorts(r + 4, surfaces),
                SModelIndex = Shorts(r + 8, models)
            };
        }
        return rows;
    }

    private GfxLightRegion[] ReadPcRegions(int field, int count)
    {
        int at = ArrayAt(field, count, 8);
        var rows = new GfxLightRegion[count];
        for (int i = 0; i < count; i++)
        {
            int r = at + i * 8, hullCount = I32(r), hullsAt = ArrayAt(r + 4, hullCount, 80);
            var hulls = new GfxLightRegionHull[hullCount];
            for (int j = 0; j < hullCount; j++)
            {
                int h = hullsAt + j * 80, axisCount = I32(h + 72), axesAt = ArrayAt(h + 76, axisCount, 20);
                var axes = new GfxLightRegionAxis[axisCount];
                for (int k = 0; k < axisCount; k++)
                {
                    int a = axesAt + k * 20;
                    axes[k] = new GfxLightRegionAxis { Dir = Floats(a, 3), MidPoint = F32(a + 12), HalfSize = F32(a + 16) };
                }
                hulls[j] = new GfxLightRegionHull { KdopMidPoint = Floats(h, 9), KdopHalfSize = Floats(h + 36, 9), AxisCount = (uint)axisCount, Axes = axes };
            }
            rows[i] = new GfxLightRegion { HullCount = hullCount, Hulls = hulls };
        }
        return rows;
    }

    private GfxWorldDpvsStatic ReadPcDpvs(int d, int surfaceCount, int smodelCount, GfxWorldDraw draw, out byte[] convertedLayers)
    {
        int staticCount = I32(d + 4), noDecalCount = I32(d + 8);
        for (int i = 0; i < 3; i++) Runtime(d + 52 + i * 4, smodelCount);
        for (int i = 0; i < 3; i++) Runtime(d + 64 + i * 4, staticCount);
        ushort[] sortedAll = Shorts(d + 76, checked(staticCount + noDecalCount));
        ushort[] sorted = sortedAll.Take(staticCount).ToArray();
        int instsAt = ArrayAt(d + 80, smodelCount, 36);
        var insts = new GfxStaticModelInst[smodelCount];
        for (int i = 0; i < smodelCount; i++)
        {
            int r = instsAt + i * 36;
            insts[i] = new GfxStaticModelInst { Bounds = BoundsAt(r), LightingOrigin = Vec(r + 24) };
        }
        int surfacesAt = ArrayAt(d + 84, surfaceCount, 24);
        var surfaces = new GfxSurface[surfaceCount];
        var layers = new List<byte>(draw.VertexLayerData.PackedLayerData);
        int baseLayerSize = layers.Count;
        for (int i = 0; i < surfaceCount; i++)
        {
            int r = surfacesAt + i * 24;
            MaterialAsset? material = Material(r + 16);
            int firstVertex = I32(r + 4), vertexCount = U16(r + 8);
            int stride = D3dbspGfxCodec.GetBackendLayerStride(material);
            if (stride == 0)
                throw new InvalidDataException($"Missing or invalid material vertex layout on world surface {i}.");
            int layerOffset = checked(firstVertex * 28);
            if (stride > 28)
            {
                layerOffset = layers.Count;
                int sourceOffset = I32(r), extraStride = stride - 28;
                if (sourceOffset < 0 || checked(sourceOffset + vertexCount * extraStride) > pcWorldExtraLayers.Length)
                    throw new InvalidDataException($"World surface {i} has an invalid auxiliary vertex-layer slice.");
                int extraNormalCount = PcExtraNormalCount(material);
                int extraTexBytes = extraStride - extraNormalCount * 4;
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    int baseOffset = checked((firstVertex + vertex) * 28);
                    if (baseOffset < 0 || baseOffset > baseLayerSize - 28)
                        throw new InvalidDataException($"World surface {i} references an invalid vertex.");
                    for (int k = 0; k < 28; k++) layers.Add(draw.VertexLayerData.PackedLayerData[baseOffset + k]);
                    int source = sourceOffset + vertex * extraStride;
                    for (int k = 0; k < extraTexBytes; k += 4)
                    {
                        layers.Add(pcWorldExtraLayers[source + k + 3]);
                        layers.Add(pcWorldExtraLayers[source + k + 2]);
                        layers.Add(pcWorldExtraLayers[source + k + 1]);
                        layers.Add(pcWorldExtraLayers[source + k]);
                    }
                    for (int k = 0; k < extraNormalCount; k++)
                    {
                        uint packed = PackPs3Normal(PcNormal(pcWorldExtraLayers, source + extraTexBytes + k * 4));
                        layers.Add((byte)(packed >> 24));
                        layers.Add((byte)(packed >> 16));
                        layers.Add((byte)(packed >> 8));
                        layers.Add((byte)packed);
                    }
                }
            }
            surfaces[i] = new GfxSurface
            {
                Triangles = new SrfTriangles
                {
                    VertexLayerData = layerOffset, BaseVertex = firstVertex, MinVertexIndex = 0,
                    VertexCount = (ushort)vertexCount, TriCount = U16(r + 10), BaseIndex = I32(r + 12)
                },
                Material = material, LightmapIndex = B(r + 20), ReflectionProbeIndex = B(r + 21), PrimaryLightIndex = B(r + 22), Flags = (GfxSurfaceFlags)B(r + 23)
            };
        }
        convertedLayers = layers.ToArray();
        int boundsAt = ArrayAt(d + 88, surfaceCount, 24);
        var bounds = new GfxSurfaceBounds[surfaceCount];
        for (int i = 0; i < surfaceCount; i++)
            bounds[i] = new GfxSurfaceBounds { Bounds = BoundsAt(boundsAt + i * 24) };
        int drawsAt = ArrayAt(d + 92, smodelCount, 76);
        var draws = new GfxStaticModelDrawInst[smodelCount];
        for (int i = 0; i < smodelCount; i++)
        {
            int r = drawsAt + i * 76;
            uint[] axis = Rows(r + 12, 3, 12, a => PackPs3Normal(Vec(a)));
            draws[i] = new GfxStaticModelDrawInst
            {
                Placement = new GfxPackedPlacement { Origin = Floats(r, 3), PackedAxis = axis, Scale = F32(r + 48) },
                Model = Model(r + 52), CullDist = U16(r + 56), LightingHandle = U16(r + 58),
                ReflectionProbeIndex = B(r + 60), PrimaryLightIndex = B(r + 61),
                Flags = (GfxStaticModelDrawInstFlags)B(r + 62), FirstMaterialSkinIndex = B(r + 63),
                GroundLighting = GfxColor.FromRgba(B(r + 64), B(r + 65), B(r + 66), B(r + 67))
            };
        }
        Runtime(d + 96, checked(surfaceCount * 8));
        Runtime(d + 100, checked(I32(d + 48) * 4), 128);
        return new GfxWorldDpvsStatic
        {
            SModelCount = (uint)smodelCount, StaticSurfaceCount = (uint)staticCount, LitSurfsBegin = U32(d + 12),
            LitSurfsEnd = U32(d + 16),
            VisibilityCounts = [U32(d + 20), U32(d + 24), U32(d + 28), U32(d + 32), U32(d + 36), U32(d + 40), U32(d + 44), U32(d + 48)],
            SortedSurfIndex = sorted, SModelInsts = insts, Surfaces = surfaces, SurfaceBounds = bounds,
            SModelDrawInsts = draws, UsageCount = U32(d + 104)
        };
    }

    private Vec3 PcNormal(int p) => PcNormal(B(p), B(p + 1), B(p + 2), B(p + 3));

    private static Vec3 PcNormal(byte[] bytes, int p) =>
        PcNormal(bytes[p], bytes[p + 1], bytes[p + 2], bytes[p + 3]);

    private static Vec3 PcNormal(byte x, byte y, byte z, byte w)
    {
        float scale = (w + 192f) / 32385f;
        return new Vec3
        {
            X = (x - 127) * scale,
            Y = (y - 127) * scale,
            Z = (z - 127) * scale
        };
    }

    private static uint PackPs3Normal(Vec3 value)
    {
        static int Quantize(float component, int scale) => checked((int)System.Math.Round(
            System.Math.Clamp((double)component, -1, 1) * scale, MidpointRounding.AwayFromZero));
        return ((uint)Quantize(value.X, 1023) & 0x7ffu) |
            (((uint)Quantize(value.Y, 1023) & 0x7ffu) << 11) |
            (((uint)Quantize(value.Z, 511) & 0x3ffu) << 22);
    }

    private static int PcExtraNormalCount(MaterialAsset? material)
    {
        int format = material?.TechniqueSet is { } technique ? (int)technique.WorldVertexFormat : 0;
        return format switch { 2 or 4 or 7 or 10 => 1, 5 or 8 or 11 => 2, _ => 0 };
    }

    private static GfxWorldDraw DrawWithLayers(GfxWorldDraw draw, byte[] layers) => new()
    {
        ReflectionProbeCount = draw.ReflectionProbeCount,
        ReflectionProbeImagePointers = draw.ReflectionProbeImagePointers,
        ReflectionProbeImages = draw.ReflectionProbeImages,
        ReflectionProbeOrigins = draw.ReflectionProbeOrigins,
        LightmapCount = draw.LightmapCount,
        Lightmaps = draw.Lightmaps,
        LightmapOverridePrimary = draw.LightmapOverridePrimary,
        LightmapOverrideSecondary = draw.LightmapOverrideSecondary,
        VertexCount = draw.VertexCount,
        VertexData = draw.VertexData,
        VertexLayerDataSize = (uint)layers.Length,
        VertexLayerData = new GfxWorldVertexLayerData { PackedLayerData = layers },
        IndexCount = draw.IndexCount,
        Indices = draw.Indices
    };

    private GfxWorldDpvsDynamic ReadPcDpvsDynamic(int d, int cellCount)
    {
        uint[] words = [U32(d), U32(d + 4)];
        uint[] counts = [U32(d + 8), U32(d + 12)];
        for (int i = 0; i < 2; i++) Runtime(d + 16 + i * 4, checked((int)words[i] * cellCount * 4));
        foreach (int i in new[] { 0, 3, 1, 4, 2, 5 })
            Runtime(d + 24 + i * 4, checked((int)words[i >= 3 ? 1 : 0] * 32), 16);
        return new GfxWorldDpvsDynamic { DynEntClientWordCount = words, DynEntClientCount = counts };
    }
}
