using IW4.Game.Codecs.GfxMap;
using IW4.Formats.D3dbsp;
using System.Buffers.Binary;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Math;
using IW4.Game.Pointers;
using System.Numerics;

namespace IW4.Formats.Codecs.D3dbsp;

internal static partial class D3dbspGfxCodec
{
    internal const int DiskTriangleSoupSize = 24;
    internal const int DiskVertexSize = 68;
    private const int DiskModelSize = 48;
    private const int PositionStride = WorldVertexCodec.PositionStride;
    private const int LayerStride = WorldVertexCodec.LayerStride;
    internal const byte NoLightmapIndex = 0x1f;
    private const int SortKeyLitDecal = 0x06;
    private const int SortKeyEffectDecal = 0x27;
    private const int SortKeyEffectAuto = 0x30;
    private const int SortKeyDistortion = 0x2b;

    public static IReadOnlyList<string> DecodeRenderMaterialNames(D3dbspFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        IReadOnlyList<ClipMaterial> materials = D3dbspCollisionCodec.DecodeMaterials(
            file.GetRequiredData(D3dbspLumpType.Materials));
        ReadOnlySpan<byte> triangleBytes = GetTriangleData(
            file,
            SelectUnlayeredGeometryFamily(file));
        int surfaceCount = GetRenderSurfaceCount(triangleBytes);
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int surfaceIndex = 0; surfaceIndex < surfaceCount; surfaceIndex++)
        {
            int materialIndex = ReadTriangleMaterialIndex(
                triangleBytes.Slice(surfaceIndex * DiskTriangleSoupSize, DiskTriangleSoupSize),
                surfaceIndex,
                materials.Count);
            names.Add(materials[materialIndex].Name ??
                throw new InvalidDataException($"Collision material row {materialIndex} has no name."));
        }
        return Array.AsReadOnly(names.OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    public static IReadOnlyList<(string Material, byte LightmapIndex, byte PrimaryLightIndex, byte ReflectionProbeIndex, IReadOnlyList<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 LightmapUv, Vector4 Color)> Vertices)>
        DecodeRenderTriangles(D3dbspFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        IReadOnlyList<ClipMaterial> materials = D3dbspCollisionCodec.DecodeMaterials(
            file.GetRequiredData(D3dbspLumpType.Materials));
        bool unlayered = SelectUnlayeredGeometryFamily(file);
        ReadOnlySpan<byte> surfaces = GetTriangleData(file, unlayered);
        ReadOnlySpan<byte> vertices = file.GetRequiredData(unlayered
            ? D3dbspLumpType.UnlayeredDrawVerts : D3dbspLumpType.DrawVerts);
        ReadOnlySpan<byte> indices = file.GetRequiredData(unlayered
            ? D3dbspLumpType.UnlayeredDrawIndices : D3dbspLumpType.DrawIndices);
        int surfaceCount = GetRenderSurfaceCount(surfaces);
        int vertexCount = GetElementCount(vertices, DiskVertexSize, "render vertex");
        int indexCount = GetElementCount(indices, sizeof(ushort), "render index");
        var result = new (string Material, byte LightmapIndex, byte PrimaryLightIndex, byte ReflectionProbeIndex, IReadOnlyList<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 LightmapUv, Vector4 Color)> Vertices)[surfaceCount];
        for (int surfaceIndex = 0; surfaceIndex < surfaceCount; surfaceIndex++)
        {
            ReadOnlySpan<byte> row = surfaces.Slice(surfaceIndex * DiskTriangleSoupSize, DiskTriangleSoupSize);
            int materialIndex = ReadTriangleMaterialIndex(row, surfaceIndex, materials.Count);
            byte lightmapIndex = row[2];
            byte reflectionProbeIndex = row[3];
            byte primaryLightIndex = row[4];
            uint firstVertexRaw = BinaryPrimitives.ReadUInt32LittleEndian(row[12..]);
            if (firstVertexRaw > int.MaxValue)
                throw new InvalidDataException($"Render surface {surfaceIndex} has an invalid first vertex.");
            int firstVertex = (int)firstVertexRaw;
            int localVertexCount = BinaryPrimitives.ReadUInt16LittleEndian(row[16..]);
            int localIndexCount = BinaryPrimitives.ReadUInt16LittleEndian(row[18..]);
            int firstIndex = BinaryPrimitives.ReadInt32LittleEndian(row[20..]);
            if (localIndexCount == 0 || localIndexCount % 3 != 0)
                throw new InvalidDataException($"Render surface {surfaceIndex} has invalid index count {localIndexCount}.");
            ValidateSlice(firstVertex, localVertexCount, vertexCount, $"Render surface {surfaceIndex} vertex");
            ValidateSlice(firstIndex, localIndexCount, indexCount, $"Render surface {surfaceIndex} index");
            var triangles = new (Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 LightmapUv, Vector4 Color)[localIndexCount];
            for (int index = 0; index < localIndexCount; index++)
            {
                int localVertex = BinaryPrimitives.ReadUInt16LittleEndian(indices.Slice((firstIndex + index) * 2, 2));
                if (localVertex >= localVertexCount)
                    throw new InvalidDataException($"Render surface {surfaceIndex} index {index} references local vertex {localVertex}; the surface has {localVertexCount} vertices.");
                ReadOnlySpan<byte> source = vertices.Slice((firstVertex + localVertex) * DiskVertexSize, DiskVertexSize);
                Vec3 position = ReadVec3(source, 0);
                Vec3 normal = ReadVec3(source, 12);
                triangles[index] = (new Vector3(position.X, position.Y, position.Z),
                    new Vector3(normal.X, normal.Y, normal.Z),
                    new Vector2(ReadSingle(source, 28), ReadSingle(source, 32)),
                    new Vector2(ReadSingle(source, 36), ReadSingle(source, 40)),
                    new Vector4(source[26] / 255f, source[25] / 255f, source[24] / 255f, source[27] / 255f));
            }
            result[surfaceIndex] = (materials[materialIndex].Name ??
                throw new InvalidDataException($"Collision material row {materialIndex} has no name."),
                lightmapIndex, primaryLightIndex, reflectionProbeIndex, Array.AsReadOnly(triangles));
        }
        return Array.AsReadOnly(result);
    }

    public static GfxWorldAsset DecodeWorld(
        string assetName,
        D3dbspFile file,
        IReadOnlyList<MaterialAsset> materials,
        int primaryLightCount,
        int sunPrimaryLightIndex,
        int ps3FragmentProgramUploadCapacity,
        uint checksum,
        GfxLightGrid lightGrid,
        IReadOnlyList<GfxLightRegion> lightRegions,
        IReadOnlyList<GfxLightmapArray> lightmaps,
        IReadOnlyList<GfxImageAsset?> reflectionProbeImages,
        IReadOnlyList<GfxReflectionProbe> reflectionProbeOrigins,
        IReadOnlyList<GfxStaticModelInst> staticModelInstances,
        IReadOnlyList<GfxStaticModelDrawInst> staticModelDrawInstances,
        Func<string, MaterialAsset?> resolveMaterial,
        Func<string, GfxImageAsset?> resolveImage,
        IReadOnlyList<ushort>? dynamicEntityCounts = null,
        bool useSourceMaterials = false,
        GfxImageAsset? outdoorImage = null,
        IReadOnlyList<float>? outdoorLookupMatrix = null,
        IReadOnlyDictionary<string, float>? materialDisplacements = null,
        int[]? staticModelDrawStarts = null,
        D3dbspStaticModelVisibility? staticModelVisibility = null,
        IReadOnlyList<GfxSky>? sourceSkies = null,
        Sunflare? sourceSun = null,
        bool shareStaticWorldDrawBases = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(lightGrid);
        ArgumentNullException.ThrowIfNull(lightRegions);
        ArgumentNullException.ThrowIfNull(lightmaps);
        ArgumentNullException.ThrowIfNull(reflectionProbeImages);
        ArgumentNullException.ThrowIfNull(reflectionProbeOrigins);
        ArgumentNullException.ThrowIfNull(staticModelInstances);
        ArgumentNullException.ThrowIfNull(staticModelDrawInstances);
        if (materialDisplacements?.Values.Any(value => !float.IsFinite(value) || value < 0) == true)
            throw new InvalidDataException("Material displacement bounds must be finite and nonnegative.");
        dynamicEntityCounts ??= [0, 0];
        if (dynamicEntityCounts.Count != 2)
        {
            throw new InvalidDataException(
                "The dynamic-entity count table must contain model and brush counts.");
        }
        if (primaryLightCount < 0 || sunPrimaryLightIndex < 0 ||
            sunPrimaryLightIndex > primaryLightCount)
        {
            throw new InvalidDataException("The primary-light range is invalid.");
        }
        if (lightRegions.Count != primaryLightCount)
        {
            throw new InvalidDataException(
                $"The light-region table has {lightRegions.Count} rows; expected {primaryLightCount}.");
        }
        if (ps3FragmentProgramUploadCapacity <= 0)
        {
            throw new InvalidDataException(
                "The PS3 template GfxWorld has no fragment-program upload capacity.");
        }
        if (reflectionProbeImages.Count == 0 ||
            reflectionProbeImages.Count != reflectionProbeOrigins.Count ||
            reflectionProbeImages.Count > byte.MaxValue)
        {
            throw new InvalidDataException(
                "The reflection-probe image and origin tables must contain the default probe and share one byte-sized count.");
        }

        bool useUnlayeredGeometry = SelectUnlayeredGeometryFamily(file);
        ReadOnlySpan<byte> triangleBytes = GetTriangleData(file, useUnlayeredGeometry);
        ReadOnlySpan<byte> vertexBytes = file.GetRequiredData(
            useUnlayeredGeometry
                ? D3dbspLumpType.UnlayeredDrawVerts
                : D3dbspLumpType.DrawVerts);
        ReadOnlySpan<byte> indexBytes = file.GetRequiredData(
            useUnlayeredGeometry
                ? D3dbspLumpType.UnlayeredDrawIndices
                : D3dbspLumpType.DrawIndices);

        int surfaceCount = GetRenderSurfaceCount(triangleBytes);
        int vertexCount = GetElementCount(vertexBytes, DiskVertexSize, "render vertex");
        int sourceIndexCount = GetElementCount(indexBytes, sizeof(ushort), "render index");
        if (vertexCount == 0)
            throw new InvalidDataException("The d3dbsp has no render vertices.");

        IReadOnlyList<GfxBrushModel> models = DecodeModels(
            file.GetRequiredData(D3dbspLumpType.Models),
            useUnlayeredGeometry,
            surfaceCount);
        int staticSurfaceCount = models.Count == 0 ? 0 : models[0].SurfaceCount;
        int staticSurfaceStart = models.Count == 0 ? 0 : models[0].StartSurfIndex;
        if (staticSurfaceCount > ushort.MaxValue)
            throw new InvalidDataException("The world-model surface count exceeds the IW4 ushort range.");

        bool hasRenderSpatial = file.HasLump(D3dbspLumpType.RenderSpatial);
        if ((useSourceMaterials || hasRenderSpatial) && staticSurfaceStart != 0)
        {
            throw new InvalidDataException("The world-model surfaces must be a prefix for native material or spatial data.");
        }

        int[] sourceSurfaceIndices = Enumerable.Range(0, surfaceCount).ToArray();
        if (useSourceMaterials)
        {
            // Package opaque backing before alpha-blended water, before building
            // contiguous index ranges and all surface-indexed native tables.
            // Runtime material indices are assigned at registration; group by
            // source material identity within each sort/light group until then.
            var worldSurfaceOrder = new (byte Sort, byte Light, int Material, int Source)[staticSurfaceCount];
            for (int index = 0; index < worldSurfaceOrder.Length; index++)
            {
                ReadOnlySpan<byte> row = triangleBytes.Slice(index * DiskTriangleSoupSize, DiskTriangleSoupSize);
                int materialIndex = ReadTriangleMaterialIndex(row, index, materials.Count);
                worldSurfaceOrder[index] = ((byte)materials[materialIndex].Info.SortKey, row[4], materialIndex, index);
            }
            Array.Sort(worldSurfaceOrder);
            for (int index = 0; index < worldSurfaceOrder.Length; index++)
                sourceSurfaceIndices[index] = worldSurfaceOrder[index].Source;
        }

        var positions = new Vec3[vertexCount];
        var packedPositions = new byte[checked(vertexCount * PositionStride)];
        // The authoring payload contains native PS3 rows for surfaces whose
        // additional UVs do not fit in DiskGfxVertex. Stock PC lump data uses
        // a different representation and still follows the standard path.
        ReadOnlySpan<byte> nativeLayers = file.GetOptionalData(D3dbspLumpType.VertexLayerData);
        ReadOnlySpan<byte> nativeLayerHeader = "IW4PS3L\u0001"u8;
        bool hasNativeLayers = nativeLayers.StartsWith(nativeLayerHeader);
        nativeLayers = hasNativeLayers ? nativeLayers[nativeLayerHeader.Length..] : [];
        int baseLayerSize = checked(vertexCount * LayerStride);
        var packedLayers = new byte[checked(baseLayerSize + nativeLayers.Length)];
        nativeLayers.CopyTo(packedLayers.AsSpan(baseLayerSize));
        for (int index = 0; index < vertexCount; index++)
        {
            ReadOnlySpan<byte> source = vertexBytes.Slice(index * DiskVertexSize, DiskVertexSize);
            Vec3 position = ReadVec3(source, 0);
            Vec3 normal = ReadVec3(source, 12);
            Vec3 tangent = ReadVec3(source, 44);
            Vec3 binormal = ReadVec3(source, 56);
            positions[index] = position;

            Span<byte> positionRow = packedPositions.AsSpan(
                index * PositionStride,
                PositionStride);
            Span<byte> layerRow = packedLayers.AsSpan(index * LayerStride, LayerStride);
            // DiskGfxVertex stores BGRA; the RSX U8N stream consumes RGBA.
            WorldVertexCodec.WriteVertex(positionRow, layerRow, position, normal, tangent, binormal,
                source[26], source[25], source[24], source[27],
                ReadSingle(source, 28), ReadSingle(source, 32), ReadSingle(source, 36), ReadSingle(source, 40));
        }

        var surfaces = new GfxSurface[surfaceCount];
        var surfaceBounds = new GfxSurfaceBounds[surfaceCount];
        var outputIndices = new List<ushort>(sourceIndexCount);
        BoundsAccumulator worldBounds = new();
        bool needsFullbrightLightmap = false;
        for (int outputIndex = 0; outputIndex < surfaceCount; outputIndex++)
        {
            int surfaceIndex = sourceSurfaceIndices[outputIndex];
            ReadOnlySpan<byte> row = triangleBytes.Slice(
                surfaceIndex * DiskTriangleSoupSize,
                DiskTriangleSoupSize);
            int materialIndex = ReadTriangleMaterialIndex(row, surfaceIndex, materials.Count);

            uint firstVertexRaw = BinaryPrimitives.ReadUInt32LittleEndian(row[12..]);
            if (firstVertexRaw > int.MaxValue)
                throw new InvalidDataException($"Render surface {surfaceIndex} has an invalid first vertex.");
            int firstVertex = (int)firstVertexRaw;
            int localVertexCount = BinaryPrimitives.ReadUInt16LittleEndian(row[16..]);
            int localIndexCount = BinaryPrimitives.ReadUInt16LittleEndian(row[18..]);
            int firstIndex = BinaryPrimitives.ReadInt32LittleEndian(row[20..]);
            if (localIndexCount == 0 || localIndexCount % 3 != 0)
            {
                throw new InvalidDataException(
                    $"Render surface {surfaceIndex} has invalid index count {localIndexCount}.");
            }
            ValidateSlice(firstVertex, localVertexCount, vertexCount, $"Render surface {surfaceIndex} vertex");
            ValidateSlice(firstIndex, localIndexCount, sourceIndexCount, $"Render surface {surfaceIndex} index");

            int vertexLayerOffset = checked(firstVertex * LayerStride);
            int nativeOffset = hasNativeLayers ? BinaryPrimitives.ReadInt32LittleEndian(row[8..]) : -1;
            if (nativeOffset != -1)
            {
                int stride = GetBackendLayerStride(materials[materialIndex]);
                if (nativeOffset < 0 || (nativeOffset & 3) != 0 ||
                    stride <= LayerStride || (long)nativeOffset + localVertexCount * stride > nativeLayers.Length)
                {
                    throw new InvalidDataException($"Render surface {surfaceIndex} has an invalid PS3 vertex-layer slice.");
                }
                vertexLayerOffset = checked(baseLayerSize + nativeOffset);
            }

            int baseIndex = outputIndices.Count;
            BoundsAccumulator bounds = new();
            string materialName = materials[materialIndex].Info.Name?.TrimStart(',') ?? "";
            float amplitude = materialDisplacements?.GetValueOrDefault(materialName) ?? 0;
            float displacement = 0;
            for (int localIndexOffset = 0; localIndexOffset < localIndexCount; localIndexOffset++)
            {
                ushort localIndex = BinaryPrimitives.ReadUInt16LittleEndian(
                    indexBytes.Slice((firstIndex + localIndexOffset) * sizeof(ushort), sizeof(ushort)));
                if (localIndex >= localVertexCount)
                {
                    throw new InvalidDataException(
                        $"Render surface {surfaceIndex} index {localIndexOffset} references local vertex {localIndex}; the surface has {localVertexCount} vertices.");
                }

                outputIndices.Add(localIndex);
                bounds.Add(positions[firstVertex + localIndex]);
                // DiskGfxVertex color is BGRA. Ocean edge weights survive BSP export in red.
                displacement = System.Math.Max(displacement, amplitude * vertexBytes[(firstVertex + localIndex) * DiskVertexSize + 26] / 255);
            }

            Bounds decodedBounds = bounds.ToBounds($"Render surface {surfaceIndex}");
            decodedBounds.HalfSize = new Vec3
            {
                X = decodedBounds.HalfSize.X + displacement, Y = decodedBounds.HalfSize.Y + displacement,
                Z = decodedBounds.HalfSize.Z + displacement
            };
            worldBounds.Add(decodedBounds);
            byte primaryLightIndex = row[4];
            if (primaryLightIndex >= primaryLightCount)
            {
                throw new InvalidDataException(
                    $"Render surface {surfaceIndex} references primary light {primaryLightIndex}; the table has {primaryLightCount} rows.");
            }
            byte sourceLightmapIndex = row[2];
            if (sourceLightmapIndex > NoLightmapIndex)
            {
                throw new InvalidDataException(
                    $"Render surface {surfaceIndex} has invalid lightmap index {sourceLightmapIndex}.");
            }
            byte outputLightmapIndex = sourceLightmapIndex;
            if (sourceLightmapIndex != NoLightmapIndex)
            {
                if (lightmaps.Count == 0)
                {
                    // Native BSP loading creates an all-white lightmap when the
                    // light-byte lump is absent. --fullbright uses the same graph
                    // while deliberately discarding any compiled light bytes.
                    outputLightmapIndex = 0;
                    needsFullbrightLightmap = true;
                }
                else if (sourceLightmapIndex >= lightmaps.Count)
                {
                    throw new InvalidDataException(
                        $"Render surface {surfaceIndex} references lightmap {sourceLightmapIndex}; the table has {lightmaps.Count} rows.");
                }
            }
            byte reflectionProbeIndex = row[3];
            if (reflectionProbeIndex >= reflectionProbeImages.Count)
            {
                throw new InvalidDataException(
                    $"Render surface {surfaceIndex} references reflection probe {reflectionProbeIndex}; the table has {reflectionProbeImages.Count} rows.");
            }

            surfaces[outputIndex] = new GfxSurface
            {
                Triangles = new SrfTriangles
                {
                    VertexLayerData = vertexLayerOffset,
                    BaseVertex = firstVertex,
                    MinVertexIndex = 0,
                    VertexCount = checked((ushort)localVertexCount),
                    TriCount = checked((ushort)(localIndexCount / 3)),
                    BaseIndex = baseIndex
                },
                Material = materials[materialIndex],
                LightmapIndex = outputLightmapIndex,
                ReflectionProbeIndex = reflectionProbeIndex,
                PrimaryLightIndex = primaryLightIndex,
                Flags = row[5] == 0
                    ? GfxSurfaceFlags.None
                    : GfxSurfaceFlags.CastsSunShadow
            };
            surfaceBounds[outputIndex] = new GfxSurfaceBounds
            {
                Bounds = decodedBounds
            };
        }

        Bounds surfaceWorld = worldBounds.ToBounds("Render surfaces");
        int staticModelCount = staticModelInstances.Count;
        if (staticModelCount != staticModelDrawInstances.Count)
        {
            throw new InvalidDataException(
                $"The render static-model graph has {staticModelCount} instance rows and " +
                $"{staticModelDrawInstances.Count} draw rows.");
        }
        if (staticModelCount > ushort.MaxValue)
        {
            throw new InvalidDataException(
                $"The render static-model count exceeds the IW4 ushort range of {ushort.MaxValue}.");
        }
        if (!hasRenderSpatial && staticModelCount > GfxAabbTree.MaxIndexCount)
        {
            throw new InvalidDataException(
                $"The canonical render AABB has {staticModelCount} static models; the PS3 SPU index scratch supports at most {GfxAabbTree.MaxIndexCount}.");
        }

        var staticModelIndices = new ushort[staticModelCount];
        var shadowStaticModelIndices = Enumerable.Range(0, primaryLightCount)
            .Select(_ => new List<ushort>())
            .ToArray();
        int authoredShadowDrawCount = 0;
        if (staticModelVisibility?.ShadowCastersByLight is { } casterLists)
        {
            if (casterLists.Count != primaryLightCount)
                throw new InvalidDataException("Authored shadow caster lists must match the primary light table.");
            int placementCount = staticModelVisibility.PlacementBounds.Count;
            authoredShadowDrawCount = staticModelDrawStarts?[placementCount] ?? placementCount;
            for (int light = 0; light < casterLists.Count; light++)
            {
                foreach (ushort placement in casterLists[light])
                {
                    if (placement >= placementCount)
                        throw new InvalidDataException($"Primary light {light} references missing static placement {placement}.");
                    int first = staticModelDrawStarts?[placement] ?? placement;
                    int end = staticModelDrawStarts?[placement + 1] ?? placement + 1;
                    for (int draw = first; draw < end; draw++)
                        shadowStaticModelIndices[light].Add(checked((ushort)draw));
                }
            }
        }
        for (int index = 0; index < staticModelCount; index++)
        {
            GfxStaticModelInst instance = staticModelInstances[index] ??
                throw new InvalidDataException($"Render static-model instance {index} is null.");
            GfxStaticModelDrawInst draw = staticModelDrawInstances[index] ??
                throw new InvalidDataException($"Render static-model draw instance {index} is null.");
            if (draw.Model is null)
            {
                throw new InvalidDataException(
                    $"Render static-model draw instance {index} has no XModel definition.");
            }

            worldBounds.Add(BoundsEndpoint(
                instance.Bounds,
                maximum: false,
                $"Render static-model instance {index} bounds"));
            worldBounds.Add(BoundsEndpoint(
                instance.Bounds,
                maximum: true,
                $"Render static-model instance {index} bounds"));
            staticModelIndices[index] = checked((ushort)index);
            if (primaryLightCount == 0)
            {
                if (draw.PrimaryLightIndex != 0)
                {
                    throw new InvalidDataException(
                        $"Render static-model draw instance {index} references primary light " +
                        $"{draw.PrimaryLightIndex}, but the world has no primary lights.");
                }
            }
            else
            {
                if (draw.PrimaryLightIndex >= primaryLightCount)
                {
                    throw new InvalidDataException(
                        $"Render static-model draw instance {index} references primary light " +
                        $"{draw.PrimaryLightIndex}; the table has {primaryLightCount} rows.");
                }
                if (index >= authoredShadowDrawCount)
                    shadowStaticModelIndices[draw.PrimaryLightIndex].Add(checked((ushort)index));
            }
        }

        Bounds world = worldBounds.ToBounds("Render world");
        GfxCell? canonicalCell = hasRenderSpatial ? null : ValidateCanonicalSourceSpatialRows(
            file, surfaceWorld, world, surfaceCount, reflectionProbeImages.Count);
        if (!hasRenderSpatial && staticSurfaceCount > GfxAabbTree.MaxIndexCount)
        {
            CoalesceStaticWorldSurfaces(
                staticSurfaceStart,
                baseLayerSize,
                ref staticSurfaceCount,
                ref surfaceCount,
                ref models,
                ref surfaces,
                ref surfaceBounds,
                ref outputIndices);
        }
        else if (useSourceMaterials && (!hasRenderSpatial || hasNativeLayers || shareStaticWorldDrawBases))
        {
            // Canonical brush maps use the standard layer stream. Their adjacent
            // compatible surfaces can share a base just like extended-layer draws.
            ShareStaticWorldDrawBases(
                staticSurfaceStart, staticSurfaceCount, baseLayerSize, surfaces, outputIndices);
        }
        SetStreamingWeights(surfaces, surfaceBounds, packedPositions, packedLayers, baseLayerSize,
            outputIndices, resolveMaterial, resolveImage);
        if (!hasRenderSpatial && staticSurfaceCount > GfxAabbTree.MaxIndexCount)
        {
            throw new InvalidDataException(
                $"The canonical render AABB still has {staticSurfaceCount} world surfaces after compatible draw coalescing; the PS3 SPU index scratch supports at most {GfxAabbTree.MaxIndexCount}.");
        }
        ushort[] worldSurfaceIndices = Enumerable.Range(staticSurfaceStart, staticSurfaceCount)
            .Select(value => checked((ushort)value))
            .ToArray();
        (GfxWorldDpvsPlanes dpvsPlanes, GfxCell[] cells, GfxCellTree[] cellTrees, ushort[] sortedSurfaceIndices) =
            canonicalCell is null
                ? DecodeRenderSpatial(file, sourceSurfaceIndices.AsSpan(0, staticSurfaceCount),
                    surfaceBounds, reflectionProbeImages.Count, staticModelInstances, staticModelDrawStarts)
                : (new GfxWorldDpvsPlanes { CellCount = 1, Nodes = [1] },
                    [canonicalCell],
                    [new GfxCellTree
                    {
                        AabbTrees = [new GfxAabbTree
                        {
                            Bounds = world,
                            SurfaceCount = checked((ushort)staticSurfaceCount),
                            StartSurfIndex = checked((ushort)staticSurfaceStart),
                            SModelIndexCount = checked((ushort)staticModelCount),
                            SModelIndexes = Array.AsReadOnly(staticModelIndices)
                        }]
                    }],
                    worldSurfaceIndices);
        uint litSurfaceEnd = checked((uint)staticSurfaceCount);
        uint emissiveSurfaceBegin = checked((uint)staticSurfaceCount);
        uint nonCameraSurfaceCount = 0;
        if (useSourceMaterials)
        {
            litSurfaceEnd = 0;
            emissiveSurfaceBegin = 0;
            foreach (ushort surfaceIndex in worldSurfaceIndices)
            {
                MaterialAsset material = surfaces[surfaceIndex].Material ??
                    throw new InvalidDataException($"Render surface {surfaceIndex} has no material.");
                int sortKey = (byte)material.Info.SortKey;
                bool isEmissive = sortKey >= SortKeyEffectDecal;
                bool hasLitTechnique = material.TechniqueSet?.TechniqueSlots.Any(slot =>
                    slot.Type == MaterialTechniqueType.Lit && slot.Technique is not null) == true;
                bool hasEmissiveTechnique = material.TechniqueSet?.TechniqueSlots.Any(slot =>
                    slot.Type == MaterialTechniqueType.Emissive && slot.Technique is not null) == true;
                // Native shadowcaster and caulk_shadow surfaces stay in the world
                // for shadow draws, outside the lit and emissive camera ranges.
                if (material.Info.Name is "w/caulk_shadow" or "w/shadowcaster" or "wc/shadowcaster" && sortKey == 34 &&
                    material.CameraRegion == GfxCameraRegionType.None && !hasLitTechnique && !hasEmissiveTechnique)
                {
                    nonCameraSurfaceCount++;
                    emissiveSurfaceBegin++;
                    continue;
                }
                GfxCameraRegionType cameraRegion = isEmissive
                    ? GfxCameraRegionType.Emissive
                    : sortKey < SortKeyLitDecal
                        ? GfxCameraRegionType.LitOpaque
                        : GfxCameraRegionType.LitTrans;
                if (string.IsNullOrWhiteSpace(material.Info.Name) ||
                    material.Info.Name.StartsWith(',') ||
                    sortKey >= 64 ||
                    material.CameraRegion != cameraRegion ||
                    (isEmissive ? hasLitTechnique || !hasEmissiveTechnique : !hasLitTechnique))
                {
                    throw new InvalidDataException(
                        $"Render surface {surfaceIndex} material '{material.Info.Name}' is outside the " +
                        "resolved native opaque/sky, decal/translucent and emissive source-material subset.");
                }
                if (sortKey < SortKeyLitDecal)
                    litSurfaceEnd++;
                if (!isEmissive)
                    emissiveSurfaceBegin++;
            }
            // The physical world-surface prefix is already ordered by material sort key.
            // Opaque/sky ends at sortKeyLitDecal; lit decals/translucency ends
            // at sortKeyEffectDecal, followed by the emissive draw range.
        }
        GfxSky[] skies = sourceSkies is not null ? sourceSkies.ToArray() : sortedSurfaceIndices
            .Select((surfaceIndex, sortedPosition) => new
            {
                Material = surfaces[surfaceIndex].Material,
                SortedPosition = sortedPosition
            })
            .Where(entry => entry.Material is not null &&
                (entry.Material.Info.GameFlags & MaterialGameFlags.Sky) != 0)
            .GroupBy(entry => entry.Material)
            .Select(group =>
            {
                MaterialAsset material = group.Key ??
                    throw new InvalidDataException("A sky surface has no material.");
                MaterialTextureDef[] colorMaps = material.Textures
                    .Where(texture => texture.Semantic == TextureSemantic.ColorMap)
                    .ToArray();
                if (colorMaps.Length != 1)
                {
                    throw new InvalidDataException(
                        $"Sky material '{material.Info.Name}' requires exactly one color-map texture; " +
                        $"found {colorMaps.Length}.");
                }
                MaterialTextureDef colorMap = colorMaps[0];
                GfxImageAsset image = colorMap.Image ?? throw new InvalidDataException(
                    $"Sky material '{material.Info.Name}' has no color-map image.");
                if (string.IsNullOrWhiteSpace(image.Name) || image.Name.StartsWith(','))
                {
                    throw new InvalidDataException(
                        $"Sky material '{material.Info.Name}' requires an owned color-map image.");
                }

                // Native sky lists address sortedSurfIndex positions, not physical
                // surface slots. Post-load surface sorting preserves these positions.
                int[] positions = group.Select(entry => entry.SortedPosition).ToArray();
                return new GfxSky
                {
                    SkySurfCount = positions.Length,
                    SkyStartSurfs = Array.AsReadOnly(positions),
                    SkyImage = image,
                    SkySamplerState = unchecked((int)((uint)(byte)colorMap.SamplerState << 24))
                };
            })
            .ToArray();
        foreach (GfxSky sky in skies)
        {
            if (sky.SkySurfCount != sky.SkyStartSurfs.Count ||
                sky.SkyStartSurfs.Any(position => position < 0 || position >= sortedSurfaceIndices.Length))
                throw new InvalidDataException("Source sky has invalid sorted surface positions.");
            if (sky.SkySurfCount != 0 && sky.SkyImage is null)
                throw new InvalidDataException("Source sky surfaces have no image.");
        }
        IReadOnlyList<GfxLightmapArray> outputLightmaps;
        if (needsFullbrightLightmap)
        {
            outputLightmaps = [GfxLightmapCodec.CreateFullbright()];
        }
        else
        {
            outputLightmaps = lightmaps;
        }
        // Native allocates this runtime bitset in 16-byte groups, then clears
        // one byte per authored surface during DPVS initialization.
        uint surfaceVisibilityWordCount = checked((uint)(
            4 * ((staticSurfaceCount + 127) >> 7)));
        uint staticModelVisibilityWordCount = checked((uint)(
            4 * ((staticModelCount + 127) >> 7)));
        var shadowSurfaceIndices = Enumerable.Range(0, primaryLightCount)
            .Select(_ => new List<ushort>())
            .ToArray();
        foreach (ushort surfaceIndex in worldSurfaceIndices)
        {
            GfxSurface surface = surfaces[surfaceIndex];
            MaterialAsset material = surface.Material ??
                throw new InvalidDataException($"Render surface {surfaceIndex} has no material.");
            if ((material.Info.GameFlags & MaterialGameFlags.ShadowCasterRouteMask) == 0)
                continue;
            // PS3 rebuilds these lists after sorting, without checking capacity.
            // Its caster predicate is the material draw token, not CastsSunShadow.
            // The token's custom index comes from ShadowCasterRouteMask. A
            // lightmapped caster belongs to its assigned primary; other casters
            // may belong to any local primary after the native volume cull.
            if ((material.Info.GameFlags & MaterialGameFlags.HasLightmap) != 0)
                shadowSurfaceIndices[surface.PrimaryLightIndex].Add(surfaceIndex);
            else
                for (int lightIndex = sunPrimaryLightIndex + 1; lightIndex < primaryLightCount; lightIndex++)
                    shadowSurfaceIndices[lightIndex].Add(surfaceIndex);
        }
        GfxShadowGeometry[] shadowGeometry = Enumerable.Range(0, primaryLightCount)
            .Select(index => new GfxShadowGeometry
            {
                SurfaceCount = checked((ushort)shadowSurfaceIndices[index].Count),
                SModelCount = checked((ushort)shadowStaticModelIndices[index].Count),
                SortedSurfIndex = shadowSurfaceIndices[index].AsReadOnly(),
                SModelIndex = shadowStaticModelIndices[index].AsReadOnly()
            })
            .ToArray();

        return new GfxWorldAsset
        {
            Name = assetName,
            BaseName = Path.GetFileNameWithoutExtension(assetName),
            PlaneCount = dpvsPlanes.Planes.Count,
            NodeCount = dpvsPlanes.Nodes.Count,
            SurfaceCount = surfaceCount,
            SkyCount = checked((uint)skies.Length),
            Skies = Array.AsReadOnly(skies),
            SunPrimaryLightIndex = sunPrimaryLightIndex,
            PrimaryLightCount = primaryLightCount,
            SortKeyLitDecal = SortKeyLitDecal,
            SortKeyEffectDecal = SortKeyEffectDecal,
            SortKeyEffectAuto = SortKeyEffectAuto,
            SortKeyDistortion = SortKeyDistortion,
            DpvsPlanes = dpvsPlanes,
            CellTreeCounts = cellTrees.Select(tree => new GfxCellTreeCount((uint)tree.AabbTrees.Count)).ToArray(),
            CellTrees = cellTrees,
            Cells = cells,
            WorldDraw = new GfxWorldDraw
            {
                ReflectionProbeCount = checked((uint)reflectionProbeImages.Count),
                ReflectionProbeImagePointers =
                    new XPointer<GfxImageAsset>[reflectionProbeImages.Count],
                ReflectionProbeImages = reflectionProbeImages,
                ReflectionProbeOrigins = reflectionProbeOrigins,
                LightmapCount = outputLightmaps.Count,
                Lightmaps = outputLightmaps,
                VertexCount = checked((uint)vertexCount),
                VertexData = new GfxWorldVertexData
                {
                    PackedVertices = packedPositions
                },
                VertexLayerDataSize = checked((uint)packedLayers.Length),
                VertexLayerData = new GfxWorldVertexLayerData
                {
                    PackedLayerData = packedLayers
                },
                IndexCount = outputIndices.Count,
                Indices = outputIndices.AsReadOnly()
            },
            LightGrid = lightGrid,
            ModelCount = models.Count,
            Models = models,
            Mins = [world.MidPoint.X, world.MidPoint.Y, world.MidPoint.Z],
            Maxs = [world.HalfSize.X, world.HalfSize.Y, world.HalfSize.Z],
            Checksum = checksum,
            Sun = sourceSun ?? new Sunflare { SunFxPosition = [0, 0, 0] },
            OutdoorLookupMatrix = outdoorLookupMatrix is { Count: > 0 }
                ? outdoorLookupMatrix
                : new float[16],
            OutdoorImage = outdoorImage,
            ShadowGeom = shadowGeometry,
            LightRegions = lightRegions,
            Dpvs = new GfxWorldDpvsStatic
            {
                SModelCount = checked((uint)staticModelCount),
                StaticSurfaceCount = checked((uint)staticSurfaceCount),
                LitSurfsBegin = 0,
                LitSurfsEnd = litSurfaceEnd,
                VisibilityCounts =
                [
                    litSurfaceEnd,
                    emissiveSurfaceBegin - nonCameraSurfaceCount,
                    emissiveSurfaceBegin - nonCameraSurfaceCount,
                    emissiveSurfaceBegin,
                    emissiveSurfaceBegin,
                    checked((uint)staticSurfaceCount),
                    staticModelVisibilityWordCount,
                    surfaceVisibilityWordCount
                ],
                SortedSurfIndex = sortedSurfaceIndices,
                SModelInsts = staticModelInstances,
                Surfaces = surfaces,
                SurfaceBounds = surfaceBounds,
                SModelDrawInsts = staticModelDrawInstances
            },
            DpvsDyn = new GfxWorldDpvsDynamic
            {
                DynEntClientWordCount =
                [
                    DynamicEntityWordCount(dynamicEntityCounts[0]),
                    DynamicEntityWordCount(dynamicEntityCounts[1])
                ],
                DynEntClientCount =
                [
                    dynamicEntityCounts[0],
                    dynamicEntityCounts[1]
                ]
            },
            MapVertexChecksum = 0,
            FogTypesAllowed = FogTypesAllowed.Normal,
            Pad279To27B = [0, 0, 0],
            // PS3 extends GfxWorld with two alternating fragment-program upload arenas.
            // Native rejects draw-route publication when this byte capacity is zero.
            FragmentProgramUploadCapacity = ps3FragmentProgramUploadCapacity
        };
    }

    private static void ShareStaticWorldDrawBases(
        int staticSurfaceStart,
        int staticSurfaceCount,
        int baseLayerSize,
        GfxSurface[] surfaces,
        List<ushort> indices)
    {
        int staticSurfaceEnd = staticSurfaceStart + staticSurfaceCount;
        for (int first = staticSurfaceStart; first < staticSurfaceEnd;)
        {
            GfxSurface original = surfaces[first];
            SrfTriangles originalTriangles = original.Triangles;
            int baseVertex = originalTriangles.BaseVertex;
            int layerBase = originalTriangles.VertexLayerData;
            int vertexEnd = baseVertex + originalTriangles.VertexCount;
            int stride = GetBackendLayerStride(original.Material);
            bool hasPackedLayer = layerBase >= baseLayerSize;
            int end = first + 1;
            if (hasPackedLayer ? stride > LayerStride : stride == LayerStride)
            {
                while (end < staticSurfaceEnd)
                {
                    GfxSurface candidate = surfaces[end];
                    SrfTriangles triangles = candidate.Triangles;
                    int candidateVertex = triangles.BaseVertex;
                    int mergedBase = Math.Min(baseVertex, candidateVertex);
                    int mergedEnd = Math.Max(vertexEnd, candidateVertex + triangles.VertexCount);
                    // One index shift must address the same vertex in both streams.
                    if (!ReferenceEquals(candidate.Material, original.Material) ||
                        candidate.PrimaryLightIndex != original.PrimaryLightIndex ||
                        (triangles.VertexLayerData >= baseLayerSize) != hasPackedLayer ||
                        (long)triangles.VertexLayerData - layerBase != (long)(candidateVertex - baseVertex) * stride ||
                        mergedEnd - mergedBase > SrfTriangles.SoftwareTriangleCullVertexLimit)
                    {
                        break;
                    }
                    if (candidateVertex < baseVertex)
                        layerBase = triangles.VertexLayerData;
                    baseVertex = mergedBase;
                    vertexEnd = mergedEnd;
                    end++;
                }
            }

            // The PS3 can combine adjacent draws with common stream bases while
            // keeping each surface's own bounds, lights and triangle range.
            for (int surfaceIndex = first; surfaceIndex < end; surfaceIndex++)
            {
                GfxSurface surface = surfaces[surfaceIndex];
                SrfTriangles triangles = surface.Triangles;
                int indexShift = triangles.BaseVertex - baseVertex;
                if (indexShift == 0)
                    continue;

                int indexEnd = triangles.BaseIndex + triangles.TriCount * 3;
                for (int index = triangles.BaseIndex; index < indexEnd; index++)
                    indices[index] = checked((ushort)(indices[index] + indexShift));

                surfaces[surfaceIndex] = new GfxSurface
                {
                    Triangles = new SrfTriangles
                    {
                        VertexLayerData = layerBase,
                        BaseVertex = baseVertex,
                        MinVertexIndex = (uint)indexShift,
                        VertexCount = triangles.VertexCount,
                        TriCount = triangles.TriCount,
                        BaseIndex = triangles.BaseIndex
                    },
                    MaterialPointer = surface.MaterialPointer,
                    Material = surface.Material,
                    LightmapIndex = surface.LightmapIndex,
                    ReflectionProbeIndex = surface.ReflectionProbeIndex,
                    PrimaryLightIndex = surface.PrimaryLightIndex,
                    Flags = surface.Flags
                };
            }
            first = end;
        }
    }

    internal static int GetBackendLayerStride(MaterialAsset? material) =>
        material?.TechniqueSet?.WorldVertexFormat is { } format &&
        WorldVertexLayout.TryGetStreamStride(
            WorldVertexLayout.ResolveGenericFallbackBackendRow(format), 1, out byte stride)
            ? stride
            : 0;

    private static void CoalesceStaticWorldSurfaces(
        int staticSurfaceStart,
        int baseLayerSize,
        ref int staticSurfaceCount,
        ref int surfaceCount,
        ref IReadOnlyList<GfxBrushModel> models,
        ref GfxSurface[] surfaces,
        ref GfxSurfaceBounds[] surfaceBounds,
        ref List<ushort> outputIndices)
    {
        int staticSurfaceEnd = checked(staticSurfaceStart + staticSurfaceCount);
        var claimedSurfaces = new bool[surfaceCount];
        for (int index = staticSurfaceStart; index < staticSurfaceEnd; index++)
            claimedSurfaces[index] = true;
        for (int modelIndex = 1; modelIndex < models.Count; modelIndex++)
        {
            GfxBrushModel model = models[modelIndex];
            if (model.SurfaceCount == 0)
                continue;
            int end = checked(model.StartSurfIndex + model.SurfaceCount);
            for (int index = model.StartSurfIndex; index < end; index++)
            {
                if (claimedSurfaces[index])
                {
                    throw new InvalidDataException(
                        $"Render brush model {modelIndex} overlaps another model at surface {index}; world-surface coalescing requires disjoint model ranges.");
                }
                claimedSurfaces[index] = true;
            }
        }

        var coalescedSurfaces = new List<GfxSurface>(surfaceCount);
        var coalescedBounds = new List<GfxSurfaceBounds>(surfaceCount);
        var coalescedIndices = new List<ushort>(outputIndices.Count);
        var oldToNew = new int[surfaceCount];
        int newStaticSurfaceCount = 0;
        for (int first = 0; first < surfaceCount;)
        {
            GfxSurface original = surfaces[first];
            SrfTriangles originalTriangles = original.Triangles;
            bool isWorldSurface = first >= staticSurfaceStart && first < staticSurfaceEnd;
            int end = first + 1;
            int baseVertex = originalTriangles.BaseVertex;
            int layerBase = originalTriangles.VertexLayerData;
            bool extendedLayers = layerBase >= baseLayerSize;
            int layerStride = extendedLayers ? GetBackendLayerStride(original.Material) : LayerStride;
            int vertexEnd = checked(baseVertex + originalTriangles.VertexCount);
            int triangleCount = originalTriangles.TriCount;
            while (isWorldSurface && end < staticSurfaceEnd)
            {
                GfxSurface candidate = surfaces[end];
                SrfTriangles candidateTriangles = candidate.Triangles;
                int candidateBase = candidateTriangles.BaseVertex;
                int candidateEnd = checked(candidateBase + candidateTriangles.VertexCount);
                int mergedBase = Math.Min(baseVertex, candidateBase);
                int mergedEnd = Math.Max(vertexEnd, candidateEnd);
                // Keep the merged draw exportable to v22's ushort index count.
                if (!ReferenceEquals(candidate.Material, original.Material) ||
                    (candidateTriangles.VertexLayerData >= baseLayerSize) != extendedLayers ||
                    (long)candidateTriangles.VertexLayerData - layerBase != (long)(candidateBase - baseVertex) * layerStride ||
                    candidate.LightmapIndex != original.LightmapIndex ||
                    candidate.ReflectionProbeIndex != original.ReflectionProbeIndex ||
                    candidate.PrimaryLightIndex != original.PrimaryLightIndex ||
                    candidate.Flags != original.Flags ||
                    mergedEnd - mergedBase > ushort.MaxValue ||
                    candidateTriangles.TriCount > ushort.MaxValue / 3 - triangleCount)
                {
                    break;
                }
                if (candidateBase < baseVertex)
                    layerBase = candidateTriangles.VertexLayerData;
                baseVertex = mergedBase;
                vertexEnd = mergedEnd;
                triangleCount += candidateTriangles.TriCount;
                end++;
            }

            int baseIndex = coalescedIndices.Count;
            for (int index = first; index < end; index++)
            {
                oldToNew[index] = coalescedSurfaces.Count;
                SrfTriangles source = surfaces[index].Triangles;
                int sourceIndexCount = checked(source.TriCount * 3);
                for (int offset = 0; offset < sourceIndexCount; offset++)
                {
                    coalescedIndices.Add(checked((ushort)(
                        source.BaseVertex + outputIndices[source.BaseIndex + offset] - baseVertex)));
                }
            }

            coalescedSurfaces.Add(new GfxSurface
            {
                Triangles = new SrfTriangles
                {
                    VertexLayerData = layerBase,
                    BaseVertex = baseVertex,
                    MinVertexIndex = 0,
                    VertexCount = checked((ushort)(vertexEnd - baseVertex)),
                    TriCount = checked((ushort)triangleCount),
                    BaseIndex = baseIndex
                },
                MaterialPointer = original.MaterialPointer,
                Material = original.Material,
                LightmapIndex = original.LightmapIndex,
                ReflectionProbeIndex = original.ReflectionProbeIndex,
                PrimaryLightIndex = original.PrimaryLightIndex,
                Flags = original.Flags
            });
            if (end == first + 1)
            {
                coalescedBounds.Add(surfaceBounds[first]);
            }
            else
            {
                var bounds = new BoundsAccumulator();
                for (int index = first; index < end; index++)
                    bounds.Add(surfaceBounds[index].Bounds);
                coalescedBounds.Add(new GfxSurfaceBounds
                {
                    Bounds = bounds.ToBounds($"Coalesced render surfaces {first}..{end - 1}"),
                    MipRadius = surfaceBounds[first].MipRadius,
                    InvHighMipRadius = surfaceBounds[first].InvHighMipRadius,
                    TailPadding = surfaceBounds[first].TailPadding
                });
            }
            if (isWorldSurface)
                newStaticSurfaceCount++;
            first = end;
        }

        var coalescedModels = new GfxBrushModel[models.Count];
        for (int modelIndex = 0; modelIndex < models.Count; modelIndex++)
        {
            GfxBrushModel model = models[modelIndex];
            int start = model.SurfaceCount == 0
                ? model.StartSurfIndex
                : oldToNew[model.StartSurfIndex];
            int count = modelIndex == 0 ? newStaticSurfaceCount : model.SurfaceCount;
            coalescedModels[modelIndex] = new GfxBrushModel
            {
                WritableMins = model.WritableMins,
                WritableMaxs = model.WritableMaxs,
                BoundsMins = model.BoundsMins,
                BoundsMaxs = model.BoundsMaxs,
                Radius = model.Radius,
                SurfaceCount = checked((ushort)count),
                StartSurfIndex = checked((ushort)start)
            };
        }

        staticSurfaceCount = newStaticSurfaceCount;
        surfaceCount = coalescedSurfaces.Count;
        models = Array.AsReadOnly(coalescedModels);
        surfaces = coalescedSurfaces.ToArray();
        surfaceBounds = coalescedBounds.ToArray();
        outputIndices = coalescedIndices;
    }

    private static uint DynamicEntityWordCount(ushort count) =>
        checked(((uint)count + 31) >> 5);

    public static (
        byte[] Triangles,
        byte[] DrawVerts,
        byte[] DrawIndices) EncodeUnlayeredGeometry(
        GfxWorldAsset world,
        ClipMapAsset clipMap,
        IReadOnlyList<D3dbspLightmapTile> lightmapTiles)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(clipMap);
        ArgumentNullException.ThrowIfNull(lightmapTiles);
        ValidateDeclaredCount(world.SurfaceCount, world.Dpvs.Surfaces.Count, "render surfaces");
        ValidateDeclaredCount(world.WorldDraw.IndexCount, world.WorldDraw.Indices.Count, "render indices");
        if (world.WorldDraw.VertexCount > int.MaxValue)
            throw new InvalidDataException("The render vertex count exceeds the process range.");
        int sourceVertexCount = (int)world.WorldDraw.VertexCount;
        int expectedPositionBytes = checked(sourceVertexCount * PositionStride);
        if (world.WorldDraw.VertexData.PackedVertices.Count != expectedPositionBytes ||
            world.WorldDraw.VertexLayerData.PackedLayerData.Count !=
                world.WorldDraw.VertexLayerDataSize)
        {
            throw new InvalidDataException(
                "The render vertex counts do not match the packed position and layer payloads.");
        }

        int[] runtimeSlotByAuthoredIndex =
            world.Dpvs.GetRuntimeSlotByAuthoredIndex();
        int outputVertexCount = 0;
        int outputIndexCount = 0;
        foreach (int runtimeSlot in runtimeSlotByAuthoredIndex)
        {
            GfxSurface surface = world.Dpvs.Surfaces[runtimeSlot] ??
                throw new InvalidDataException(
                    $"Render surface runtime row {runtimeSlot} is null.");
            outputVertexCount = checked(
                outputVertexCount + surface.Triangles.VertexCount);
            outputIndexCount = checked(
                outputIndexCount + surface.Triangles.TriCount * 3);
        }

        byte[] packedPositions = world.WorldDraw.VertexData.PackedVertices.ToArray();
        byte[] packedLayers = world.WorldDraw.VertexLayerData.PackedLayerData.ToArray();
        var trianglesData = new byte[checked(
            runtimeSlotByAuthoredIndex.Length * DiskTriangleSoupSize)];
        var vertexData = new byte[checked(outputVertexCount * DiskVertexSize)];
        var indexData = new byte[checked(outputIndexCount * sizeof(ushort))];
        int outputFirstVertex = 0;
        int outputFirstIndex = 0;
        for (int authoredIndex = 0;
             authoredIndex < runtimeSlotByAuthoredIndex.Length;
             authoredIndex++)
        {
            int runtimeSlot = runtimeSlotByAuthoredIndex[authoredIndex];
            GfxSurface surface = world.Dpvs.Surfaces[runtimeSlot] ??
                throw new InvalidDataException(
                    $"Render surface runtime row {runtimeSlot} is null.");
            SrfTriangles triangles = surface.Triangles ??
                throw new InvalidDataException(
                    $"Render surface row {authoredIndex} has no triangle range.");
            if ((surface.Flags & ~GfxSurfaceFlags.CastsSunShadow) != 0)
            {
                throw new NotSupportedException(
                    $"Render surface row {authoredIndex} contains unsupported flags 0x{(byte)surface.Flags:X2}.");
            }
            if (surface.PrimaryLightIndex >= world.PrimaryLightCount)
            {
                throw new InvalidDataException(
                    $"Render surface row {authoredIndex} references primary light {surface.PrimaryLightIndex}; the table has {world.PrimaryLightCount} rows.");
            }
            if (surface.ReflectionProbeIndex >= world.WorldDraw.ReflectionProbeCount)
            {
                throw new InvalidDataException(
                    $"Render surface row {authoredIndex} references reflection probe {surface.ReflectionProbeIndex}; the table has {world.WorldDraw.ReflectionProbeCount} rows.");
            }

            int indexCount = checked(triangles.TriCount * 3);
            ValidateSlice(
                triangles.BaseIndex,
                indexCount,
                world.WorldDraw.Indices.Count,
                $"Render surface row {authoredIndex} index");
            if (triangles.MinVertexIndex > int.MaxValue)
            {
                throw new InvalidDataException(
                    $"Render surface row {authoredIndex} has an invalid minimum vertex index.");
            }
            int firstSourceIndex = (int)triangles.MinVertexIndex;
            int firstWorldVertex = checked(triangles.BaseVertex + firstSourceIndex);
            ValidateSlice(
                firstWorldVertex,
                triangles.VertexCount,
                sourceVertexCount,
                $"Render surface row {authoredIndex} vertex");

            int layerStride = ResolveLayerStride(
                world,
                surface,
                authoredIndex);
            ValidateLayerSlice(
                triangles,
                layerStride,
                packedLayers.Length,
                authoredIndex);
            D3dbspLightmapTile? lightmapTile = ResolveLightmapTile(
                surface,
                firstSourceIndex,
                layerStride,
                packedLayers,
                lightmapTiles,
                authoredIndex);

            int materialIndex = FindMaterialIndex(
                clipMap.Materials,
                surface.Material,
                authoredIndex);
            if (materialIndex > ushort.MaxValue)
            {
                throw new InvalidDataException(
                    $"Render surface row {authoredIndex} material exceeds the v22 ushort range.");
            }

            Span<byte> row = trianglesData.AsSpan(
                authoredIndex * DiskTriangleSoupSize,
                DiskTriangleSoupSize);
            BinaryPrimitives.WriteUInt16LittleEndian(row, (ushort)materialIndex);
            row[2] = lightmapTile?.D3dbspLightmapIndex ?? NoLightmapIndex;
            row[3] = surface.ReflectionProbeIndex;
            row[4] = surface.PrimaryLightIndex;
            row[5] = (surface.Flags & GfxSurfaceFlags.CastsSunShadow) != 0
                ? (byte)1
                : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(row[8..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(
                row[12..],
                checked((uint)outputFirstVertex));
            BinaryPrimitives.WriteUInt16LittleEndian(row[16..], triangles.VertexCount);
            BinaryPrimitives.WriteUInt16LittleEndian(row[18..], checked((ushort)indexCount));
            BinaryPrimitives.WriteInt32LittleEndian(row[20..], outputFirstIndex);

            for (int vertexSlot = 0;
                 vertexSlot < triangles.VertexCount;
                 vertexSlot++)
            {
                int sourceIndex = checked(firstSourceIndex + vertexSlot);
                int worldVertexIndex = checked(triangles.BaseVertex + sourceIndex);
                int layerOffset = checked(
                    triangles.VertexLayerData + sourceIndex * layerStride);
                WriteDiskVertex(
                    vertexData.AsSpan(
                        checked((outputFirstVertex + vertexSlot) * DiskVertexSize),
                        DiskVertexSize),
                    packedPositions.AsSpan(
                        checked(worldVertexIndex * PositionStride),
                        PositionStride),
                    packedLayers.AsSpan(layerOffset, LayerStride),
                    lightmapTile,
                    authoredIndex,
                    vertexSlot);
            }

            for (int indexOffset = 0; indexOffset < indexCount; indexOffset++)
            {
                ushort sourceIndex = world.WorldDraw.Indices[
                    triangles.BaseIndex + indexOffset];
                int localIndex = sourceIndex - firstSourceIndex;
                if ((uint)localIndex >= triangles.VertexCount)
                {
                    throw new InvalidDataException(
                        $"Render surface row {authoredIndex} index {indexOffset} references source vertex {sourceIndex}; expected {firstSourceIndex}..{firstSourceIndex + triangles.VertexCount - 1}.");
                }
                BinaryPrimitives.WriteUInt16LittleEndian(
                    indexData.AsSpan(
                        checked((outputFirstIndex + indexOffset) * sizeof(ushort)),
                        sizeof(ushort)),
                    checked((ushort)localIndex));
            }

            outputFirstVertex = checked(
                outputFirstVertex + triangles.VertexCount);
            outputFirstIndex = checked(outputFirstIndex + indexCount);
        }

        return (trianglesData, vertexData, indexData);
    }

    internal static IEnumerable<(GfxSurface Surface, int LayerStride)> EnumerateSourceSurfaces(GfxWorldAsset world)
    {
        int[] slots = world.Dpvs.GetRuntimeSlotByAuthoredIndex();
        for (int i = 0; i < slots.Length; i++)
        {
            GfxSurface surface = world.Dpvs.Surfaces[slots[i]];
            SrfTriangles range = surface.Triangles;
            int stride = ResolveLayerStride(world, surface, i);
            ValidateLayerSlice(range, stride, world.WorldDraw.VertexLayerData.PackedLayerData.Count, i);
            ValidateSlice(checked(range.BaseVertex + (int)range.MinVertexIndex), range.VertexCount,
                world.WorldDraw.VertexData.PackedVertices.Count / PositionStride, "Source surface vertices");
            ValidateSlice(range.BaseIndex, range.TriCount * 3, world.WorldDraw.Indices.Count, "Source surface indices");
            yield return (surface, stride);
        }
    }

    private static int ResolveLayerStride(
        GfxWorldAsset world,
        GfxSurface surface,
        int surfaceIndex)
    {
        int stride = GetBackendLayerStride(surface.Material);
        if (stride >= LayerStride)
            return stride;

        if (world.WorldDraw.VertexLayerDataSize ==
            checked(world.WorldDraw.VertexCount * LayerStride))
        {
            return LayerStride;
        }

        throw new NotSupportedException(
            $"Render surface row {surfaceIndex} has no resolved PS3 world-vertex layout.");
    }

    private static void ValidateLayerSlice(
        SrfTriangles triangles,
        int layerStride,
        int layerByteCount,
        int surfaceIndex)
    {
        if (triangles.VertexCount == 0)
        {
            throw new InvalidDataException(
                $"Render surface row {surfaceIndex} has no vertices.");
        }
        long firstOffset = triangles.VertexLayerData +
            (long)triangles.MinVertexIndex * layerStride;
        long lastEnd = firstOffset + (long)triangles.VertexCount * layerStride;
        if (firstOffset < 0 || lastEnd > layerByteCount)
        {
            throw new InvalidDataException(
                $"Render surface row {surfaceIndex} vertex-layer slice {firstOffset}..{lastEnd} exceeds the {layerByteCount}-byte payload.");
        }
    }

    internal static byte SourceLightmapIndex(GfxSurface surface)
    {
        // Stock PS3 unlit HDR portals can retain an atlas index with non-UV
        // values in the lightmap slot (mp_crash, correlated with R_SurfCalculateMagicPortalVerts).
        const MaterialGameFlags lighting = MaterialGameFlags.MagicPortal | MaterialGameFlags.HasLightmap;
        return (surface.Material?.Info.GameFlags & lighting) == MaterialGameFlags.MagicPortal
            ? NoLightmapIndex : surface.LightmapIndex;
    }

    private static D3dbspLightmapTile? ResolveLightmapTile(
        GfxSurface surface,
        int firstSourceIndex,
        int layerStride,
        ReadOnlySpan<byte> packedLayers,
        IReadOnlyList<D3dbspLightmapTile> lightmapTiles,
        int surfaceIndex)
    {
        if (SourceLightmapIndex(surface) == NoLightmapIndex)
            return null;

        D3dbspLightmapTile[] candidates = lightmapTiles
            .Where(tile => tile.RuntimeLightmapIndex == surface.LightmapIndex)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new InvalidDataException(
                $"Render surface row {surfaceIndex} references runtime lightmap {surface.LightmapIndex}, which has no d3dbsp tiles.");
        }

        double sumU = 0;
        double sumV = 0;
        for (int vertexSlot = 0;
             vertexSlot < surface.Triangles.VertexCount;
             vertexSlot++)
        {
            int sourceIndex = checked(firstSourceIndex + vertexSlot);
            int layerOffset = checked(
                surface.Triangles.VertexLayerData + sourceIndex * layerStride);
            sumU += ReadSingleBigEndian(packedLayers[layerOffset..], 12);
            sumV += ReadSingleBigEndian(packedLayers[layerOffset..], 16);
        }

        float meanU = checked((float)(sumU / surface.Triangles.VertexCount));
        float meanV = checked((float)(sumV / surface.Triangles.VertexCount));
        if (!float.IsFinite(meanU) || !float.IsFinite(meanV))
        {
            throw new InvalidDataException(
                $"Render surface row {surfaceIndex} has non-finite lightmap coordinates.");
        }
        D3dbspLightmapTile layout = candidates[0];
        int tileX = System.Math.Clamp(
            (int)MathF.Floor(meanU * layout.TilesWide),
            0,
            layout.TilesWide - 1);
        int tileY = System.Math.Clamp(
            (int)MathF.Floor(meanV * layout.TilesHigh),
            0,
            layout.TilesHigh - 1);
        D3dbspLightmapTile? selected = candidates
            .Cast<D3dbspLightmapTile?>()
            .SingleOrDefault(tile =>
                tile!.Value.TileX == tileX && tile.Value.TileY == tileY);
        if (!selected.HasValue)
        {
            throw new InvalidDataException(
                $"Render surface row {surfaceIndex} lightmap coordinates resolve to missing tile ({tileX}, {tileY}).");
        }

        const float tolerance = 1.0f / 4096.0f;
        D3dbspLightmapTile result = selected.Value;
        for (int vertexSlot = 0;
             vertexSlot < surface.Triangles.VertexCount;
             vertexSlot++)
        {
            int sourceIndex = checked(firstSourceIndex + vertexSlot);
            int layerOffset = checked(
                surface.Triangles.VertexLayerData + sourceIndex * layerStride);
            float sourceU = result.ToD3dbspU(
                ReadSingleBigEndian(packedLayers[layerOffset..], 12));
            float sourceV = result.ToD3dbspV(
                ReadSingleBigEndian(packedLayers[layerOffset..], 16));
            if (!float.IsFinite(sourceU) || !float.IsFinite(sourceV) ||
                sourceU < -tolerance || sourceU > 1.0f + tolerance ||
                sourceV < -tolerance || sourceV > 1.0f + tolerance)
            {
                throw new NotSupportedException(
                    $"Render surface row {surfaceIndex} crosses reconstructed lightmap tile {result.D3dbspLightmapIndex}.");
            }
        }

        return result;
    }

    private static void WriteDiskVertex(
        Span<byte> row,
        ReadOnlySpan<byte> position,
        ReadOnlySpan<byte> layer,
        D3dbspLightmapTile? lightmapTile,
        int surfaceIndex,
        int vertexSlot)
    {
        float x = ReadSingleBigEndian(position, 0);
        float y = ReadSingleBigEndian(position, 4);
        float z = ReadSingleBigEndian(position, 8);
        float binormalSign = ReadSingleBigEndian(position, 12);
        if (binormalSign is not (1.0f or -1.0f))
        {
            throw new NotSupportedException(
                $"Render surface row {surfaceIndex} vertex {vertexSlot} has binormal sign {binormalSign}; expected +1 or -1.");
        }

        Vec3 normal = UnpackSignedNormal(
            BinaryPrimitives.ReadUInt32BigEndian(layer[20..]));
        Vec3 tangent = UnpackSignedNormal(
            BinaryPrimitives.ReadUInt32BigEndian(layer[24..]));
        Vec3 binormal = new()
        {
            X = (normal.Y * tangent.Z - normal.Z * tangent.Y) * binormalSign,
            Y = (normal.Z * tangent.X - normal.X * tangent.Z) * binormalSign,
            Z = (normal.X * tangent.Y - normal.Y * tangent.X) * binormalSign
        };

        WriteVec3LittleEndian(row, 0, new Vec3 { X = x, Y = y, Z = z });
        WriteVec3LittleEndian(row, 12, normal);
        // Packed RSX color is RGBA; DiskGfxVertex stores BGRA.
        row[24] = layer[2];
        row[25] = layer[1];
        row[26] = layer[0];
        row[27] = layer[3];
        WriteSingleLittleEndian(row, 28, ReadSingleBigEndian(layer, 4));
        WriteSingleLittleEndian(row, 32, ReadSingleBigEndian(layer, 8));
        float lightmapU = ReadSingleBigEndian(layer, 12);
        float lightmapV = ReadSingleBigEndian(layer, 16);
        if (lightmapTile is { } tile)
        {
            lightmapU = tile.ToD3dbspU(lightmapU);
            lightmapV = tile.ToD3dbspV(lightmapV);
        }
        WriteSingleLittleEndian(row, 36, lightmapU);
        WriteSingleLittleEndian(row, 40, lightmapV);
        WriteVec3LittleEndian(row, 44, tangent);
        WriteVec3LittleEndian(row, 56, binormal);
    }

    public static byte[] EncodeCanonicalUnlayeredAabbTree(GfxWorldAsset world, int? packedSurfaceCount)
    {
        ArgumentNullException.ThrowIfNull(world);
        var data = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(4),
            checked((uint)(packedSurfaceCount ?? world.Dpvs.Surfaces.Count)));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0);
        return data;
    }

    public static byte[] EncodeCanonicalCell(GfxWorldAsset world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Bounds bounds = ReadWorldBounds(world);
        Vec3 mins = BoundsEndpoint(bounds, maximum: false, "Render world");
        Vec3 maxs = BoundsEndpoint(bounds, maximum: true, "Render world");
        if (world.WorldDraw.ReflectionProbeCount == 0 ||
            world.WorldDraw.ReflectionProbeCount > byte.MaxValue ||
            world.WorldDraw.ReflectionProbeImages.Count !=
                world.WorldDraw.ReflectionProbeCount ||
            world.WorldDraw.ReflectionProbeOrigins.Count !=
                world.WorldDraw.ReflectionProbeCount)
        {
            throw new InvalidDataException(
                "The render reflection-probe tables must contain the default probe and share one byte-sized count.");
        }
        int cellProbeCount = world.WorldDraw.ReflectionProbeCount == 1
            ? 1
            : checked((int)world.WorldDraw.ReflectionProbeCount - 1);
        if (cellProbeCount > 112 - 45)
        {
            throw new NotSupportedException(
                $"The canonical v22 cell can hold at most {112 - 45} reflection-probe indices.");
        }

        var data = new byte[112];
        WriteVec3LittleEndian(data, 0, mins);
        WriteVec3LittleEndian(data, 12, maxs);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 0);
        data[44] = checked((byte)cellProbeCount);
        if (world.WorldDraw.ReflectionProbeCount == 1)
        {
            data[45] = 0;
        }
        else
        {
            for (int index = 0; index < cellProbeCount; index++)
                data[45 + index] = checked((byte)(index + 1));
        }
        return data;
    }

    public static byte[] EncodeModels(
        GfxWorldAsset world,
        ClipMapAsset clipMap,
        D3dbspTriggerCollisionExport collisionExport, int? packedSurfaceCount)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(clipMap);
        ArgumentNullException.ThrowIfNull(collisionExport);
        ValidateDeclaredCount(world.ModelCount, world.Models.Count, "render models");
        ValidateDeclaredCount(clipMap.NumSubModels, clipMap.CModels.Count, "collision models");
        if (world.Models.Count == 0 || world.Models.Count != clipMap.CModels.Count)
        {
            throw new NotSupportedException(
                "Render and collision model tables must have the same nonzero row count.");
        }

        int modelCount = checked(world.Models.Count + collisionExport.SyntheticModels.Count);
        var data = new byte[checked(modelCount * DiskModelSize)];
        for (int index = 0; index < world.Models.Count; index++)
        {
            GfxBrushModel model = world.Models[index] ??
                throw new InvalidDataException($"Render model row {index} is null.");
            Vec3 midpoint = ReadVec3(model.BoundsMins, $"Render model row {index} midpoint");
            Vec3 halfSize = ReadVec3(model.BoundsMaxs, $"Render model row {index} half-size");
            if (halfSize.X < 0 || halfSize.Y < 0 || halfSize.Z < 0)
                throw new InvalidDataException($"Render model row {index} has a negative half-size.");
            ValidateSlice(
                model.SurfaceCount == 0 ? 0 : model.StartSurfIndex,
                model.SurfaceCount,
                world.Dpvs.Surfaces.Count,
                $"Render model row {index} surface");

            Span<byte> row = data.AsSpan(index * DiskModelSize, DiskModelSize);
            WriteVec3LittleEndian(row, 0, Subtract(midpoint, halfSize));
            WriteVec3LittleEndian(row, 12, Add(midpoint, halfSize));
            BinaryPrimitives.WriteUInt16LittleEndian(row[24..], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(row[26..],
                model.SurfaceCount == 0 ? (ushort)0 : model.StartSurfIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(row[28..], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(row[30..], index == 0 && packedSurfaceCount is { } count
                ? checked((ushort)count) : model.SurfaceCount);

            if (index == 0)
                continue;
            CLeaf leaf = clipMap.CModels[index].Leaf;
            ValidateSlice(
                leaf.FirstCollAabbIndex,
                leaf.CollAabbCount,
                clipMap.AabbTrees.Count,
                $"Collision model row {index} AABB");
            IReadOnlyList<ushort> brushes = D3dbspCollisionCodec.GetTerminalBrushesForEncoding(
                clipMap,
                leaf,
                $"Collision model row {index}");
            int firstBrush = brushes.Count == 0 ? 0 : brushes[0];
            for (int brush = 0; brush < brushes.Count; brush++)
            {
                if (brushes[brush] != firstBrush + brush)
                {
                    throw new NotSupportedException(
                        $"Collision model row {index} brush references are not one ascending contiguous slice.");
                }
            }
            BinaryPrimitives.WriteInt32LittleEndian(row[32..], leaf.FirstCollAabbIndex);
            BinaryPrimitives.WriteInt32LittleEndian(row[36..], leaf.CollAabbCount);
            BinaryPrimitives.WriteInt32LittleEndian(row[40..], firstBrush);
            BinaryPrimitives.WriteInt32LittleEndian(row[44..], brushes.Count);
        }

        for (int syntheticIndex = 0;
             syntheticIndex < collisionExport.SyntheticModels.Count;
             syntheticIndex++)
        {
            D3dbspSyntheticBrushModel model =
                collisionExport.SyntheticModels[syntheticIndex] ??
                throw new InvalidDataException(
                    $"Synthetic brush model row {syntheticIndex} is null.");
            ValidateSlice(
                model.FirstBrush,
                model.BrushCount,
                collisionExport.Brushes.Count,
                $"Synthetic brush model row {syntheticIndex} brush");
            if (model.BrushCount == 0)
            {
                throw new InvalidDataException(
                    $"Synthetic brush model row {syntheticIndex} has no collision brushes.");
            }

            Vec3 mins = BoundsEndpoint(
                model.Bounds,
                maximum: false,
                $"Synthetic brush model row {syntheticIndex} bounds");
            Vec3 maxs = BoundsEndpoint(
                model.Bounds,
                maximum: true,
                $"Synthetic brush model row {syntheticIndex} bounds");
            Span<byte> row = data.AsSpan(
                checked((world.Models.Count + syntheticIndex) * DiskModelSize),
                DiskModelSize);
            WriteVec3LittleEndian(row, 0, mins);
            WriteVec3LittleEndian(row, 12, maxs);
            BinaryPrimitives.WriteInt32LittleEndian(row[32..], 0);
            BinaryPrimitives.WriteInt32LittleEndian(row[36..], 0);
            BinaryPrimitives.WriteInt32LittleEndian(row[40..], model.FirstBrush);
            BinaryPrimitives.WriteInt32LittleEndian(row[44..], model.BrushCount);
        }

        return data;
    }

    private static IReadOnlyList<GfxBrushModel> DecodeModels(
        ReadOnlySpan<byte> data,
        bool useUnlayeredSurfaceRange,
        int surfaceCount)
    {
        int count = GetElementCount(data, DiskModelSize, "render brush model");
        if (count == 0)
            throw new InvalidDataException("The d3dbsp has no world brush model.");

        int rangeOffset = useUnlayeredSurfaceRange ? 2 : 0;
        var models = new GfxBrushModel[count];
        for (int index = 0; index < models.Length; index++)
        {
            ReadOnlySpan<byte> row = data.Slice(index * DiskModelSize, DiskModelSize);
            Vec3 mins = ReadVec3(row, 0);
            Vec3 maxs = ReadVec3(row, 12);
            ValidateBounds(mins, maxs, $"Render brush model {index}");
            int firstSurface = BinaryPrimitives.ReadUInt16LittleEndian(row[(24 + rangeOffset)..]);
            int modelSurfaceCount = BinaryPrimitives.ReadUInt16LittleEndian(row[(28 + rangeOffset)..]);
            if (modelSurfaceCount == 0)
                firstSurface = ushort.MaxValue;
            else
                ValidateSlice(firstSurface, modelSurfaceCount, surfaceCount, $"Render brush model {index} surface");

            Vec3 midpoint = new()
            {
                X = (float)(((double)mins.X + maxs.X) * 0.5),
                Y = (float)(((double)mins.Y + maxs.Y) * 0.5),
                Z = (float)(((double)mins.Z + maxs.Z) * 0.5)
            };
            Vec3 halfSize = new()
            {
                X = midpoint.X - mins.X,
                Y = midpoint.Y - mins.Y,
                Z = midpoint.Z - mins.Z
            };
            models[index] = new GfxBrushModel
            {
                // The first IW4 Bounds is writable runtime state. Authored
                // d3dbsp input supplies only the immutable second Bounds.
                BoundsMins = [midpoint.X, midpoint.Y, midpoint.Z],
                BoundsMaxs = [halfSize.X, halfSize.Y, halfSize.Z],
                Radius = MathF.Sqrt(
                    halfSize.X * halfSize.X +
                    halfSize.Y * halfSize.Y +
                    halfSize.Z * halfSize.Z),
                SurfaceCount = checked((ushort)modelSurfaceCount),
                StartSurfIndex = checked((ushort)firstSurface)
            };
        }

        return Array.AsReadOnly(models);
    }

    private static ReadOnlySpan<byte> SelectRequiredLump(
        D3dbspFile file,
        D3dbspLumpType preferred,
        D3dbspLumpType fallback) =>
        file.HasLump(preferred)
            ? file.GetRequiredData(preferred)
            : file.GetRequiredData(fallback);

    private static ReadOnlySpan<byte> GetTriangleData(
        D3dbspFile file,
        bool useUnlayeredGeometry) =>
        file.GetRequiredData(useUnlayeredGeometry
            ? D3dbspLumpType.UnlayeredTriangles
            : D3dbspLumpType.Triangles);

    private static int GetRenderSurfaceCount(ReadOnlySpan<byte> triangleBytes)
    {
        int count = GetElementCount(triangleBytes, DiskTriangleSoupSize, "render triangle soup");
        if (count == 0)
            throw new InvalidDataException("The d3dbsp has no render surfaces.");
        if (count > ushort.MaxValue)
            throw new InvalidDataException("The render surface count exceeds the IW4 ushort range.");
        return count;
    }

    private static int ReadTriangleMaterialIndex(
        ReadOnlySpan<byte> row,
        int surfaceIndex,
        int materialCount)
    {
        int index = BinaryPrimitives.ReadUInt16LittleEndian(row);
        if ((uint)index >= (uint)materialCount)
        {
            throw new InvalidDataException(
                $"Render surface {surfaceIndex} references material {index}; the material table has {materialCount} rows.");
        }
        return index;
    }

    private static bool SelectUnlayeredGeometryFamily(D3dbspFile file)
    {
        int unlayeredCount = new[]
        {
            D3dbspLumpType.UnlayeredTriangles,
            D3dbspLumpType.UnlayeredDrawVerts,
            D3dbspLumpType.UnlayeredDrawIndices
        }.Count(file.HasLump);
        int layeredCount = new[]
        {
            D3dbspLumpType.Triangles,
            D3dbspLumpType.DrawVerts,
            D3dbspLumpType.DrawIndices
        }.Count(file.HasLump);
        if (unlayeredCount is 1 or 2 || layeredCount is 1 or 2)
        {
            throw new InvalidDataException(
                "The d3dbsp contains an incomplete layered or unlayered render-geometry lump family.");
        }
        if (unlayeredCount == 0 && layeredCount == 0)
        {
            throw new InvalidDataException(
                "The d3dbsp contains no complete render-geometry lump family.");
        }

        return unlayeredCount == 3;
    }

    private static GfxCell ValidateCanonicalSourceSpatialRows(
        D3dbspFile file,
        Bounds surfaceBounds,
        Bounds worldBounds,
        int surfaceCount,
        int reflectionProbeCount)
    {
        ReadOnlySpan<byte> aabb = SelectRequiredLump(
            file,
            D3dbspLumpType.UnlayeredAabbTrees,
            D3dbspLumpType.AabbTrees);
        if (aabb.Length != 12 ||
            BinaryPrimitives.ReadUInt32LittleEndian(aabb) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(aabb[4..]) != (uint)surfaceCount ||
            BinaryPrimitives.ReadUInt32LittleEndian(aabb[8..]) != 0)
        {
            throw new NotSupportedException(
                "Strict fastfile conversion requires one terminal render AABB covering every surface and no static models.");
        }

        ReadOnlySpan<byte> cell = file.GetRequiredData(D3dbspLumpType.Cells);
        if (cell.Length != 112 ||
            BinaryPrimitives.ReadUInt16LittleEndian(cell[24..]) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(cell[26..]) != 0 ||
            cell.Slice(28, 16).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new NotSupportedException(
                "Strict fastfile conversion requires one render cell with no portal or auxiliary metadata.");
        }
        byte[] cellProbes = DecodeCellProbeIndices(cell, reflectionProbeCount);
        // The canonical compiler profile uses native probe zero when no probe is authored.
        if (cellProbes.Length == 0)
            cellProbes = [0];
        Vec3 sourceMins = ReadVec3(cell, 0);
        Vec3 sourceMaxs = ReadVec3(cell, 12);
        ValidateBounds(sourceMins, sourceMaxs, "Render cell");
        Vec3 decodedMins = BoundsEndpoint(surfaceBounds, maximum: false, "Render surfaces");
        Vec3 decodedMaxs = BoundsEndpoint(surfaceBounds, maximum: true, "Render surfaces");
        if (sourceMins.X > decodedMins.X ||
            sourceMins.Y > decodedMins.Y ||
            sourceMins.Z > decodedMins.Z ||
            sourceMaxs.X < decodedMaxs.X ||
            sourceMaxs.Y < decodedMaxs.Y ||
            sourceMaxs.Z < decodedMaxs.Z)
        {
            throw new NotSupportedException(
                "The compiled render-cell bounds do not contain the canonical all-surface world bounds.");
        }

        // Source cells cover compiled surfaces. Models imported from entities
        // can extend beyond them and must remain inside the final render cell.
        var cellBounds = new BoundsAccumulator();
        cellBounds.Add(sourceMins);
        cellBounds.Add(sourceMaxs);
        cellBounds.Add(worldBounds);
        Bounds expandedCell = cellBounds.ToBounds("Render cell including models");
        return new GfxCell
        {
            Bounds = expandedCell,
            ReflectionProbeCount = checked((byte)cellProbes.Length),
            Pad21 = [0, 0, 0],
            ReflectionProbes = Array.AsReadOnly(cellProbes)
        };
    }

    private static byte[] DecodeCellProbeIndices(ReadOnlySpan<byte> cell, int reflectionProbeCount)
    {
        int cellProbeCount = cell[44];
        if (cellProbeCount > cell.Length - 45 ||
            cell[(45 + cellProbeCount)..].IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new InvalidDataException(
                "The render cell has an invalid reflection-probe list.");
        }
        byte[] cellProbes = cell.Slice(45, cellProbeCount).ToArray();
        if (cellProbes.Any(index => index >= reflectionProbeCount))
        {
            throw new InvalidDataException(
                "The render cell references a reflection probe outside the world table.");
        }
        return cellProbes;
    }

    private static Bounds ReadWorldBounds(GfxWorldAsset world)
    {
        Vec3 midpoint = ReadVec3(world.Mins, "Render world midpoint");
        Vec3 halfSize = ReadVec3(world.Maxs, "Render world half-size");
        if (halfSize.X < 0 || halfSize.Y < 0 || halfSize.Z < 0)
            throw new InvalidDataException("The render world has a negative half-size.");
        return new Bounds { MidPoint = midpoint, HalfSize = halfSize };
    }

    private static int GetElementCount(
        ReadOnlySpan<byte> data,
        int elementSize,
        string description)
    {
        if (data.Length % elementSize != 0)
        {
            throw new InvalidDataException(
                $"The {description} lump length {data.Length} is not divisible by {elementSize}.");
        }
        return data.Length / elementSize;
    }

    private static void ValidateSlice(int first, int count, int total, string description)
    {
        if (first < 0 || count < 0 || first > total - count)
        {
            throw new InvalidDataException(
                $"{description} slice {first}..{first + (long)count} exceeds the {total}-row table.");
        }
    }

    private static void ValidateBounds(Vec3 mins, Vec3 maxs, string description)
    {
        RequireFinite(mins, description);
        RequireFinite(maxs, description);
        if (mins.X > maxs.X || mins.Y > maxs.Y || mins.Z > maxs.Z)
            throw new InvalidDataException($"{description} has reversed bounds.");
    }

    private static void RequireFinite(Vec3 value, string description)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new InvalidDataException($"{description} contains a non-finite component.");
    }

    private static Vec3 ReadVec3(ReadOnlySpan<byte> data, int offset) => new()
    {
        X = ReadSingle(data, offset),
        Y = ReadSingle(data, offset + 4),
        Z = ReadSingle(data, offset + 8)
    };

    private static float ReadSingle(ReadOnlySpan<byte> data, int offset) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data[offset..]));

    private static int FindMaterialIndex(
        IReadOnlyList<ClipMaterial> materials,
        MaterialAsset? material,
        int surfaceIndex)
    {
        string name = material?.Info?.Name ??
            throw new InvalidDataException($"Render surface row {surfaceIndex} has no material name.");
        if (name.Length != 0 && name[0] == ',')
            name = name[1..];

        if (string.Equals(name, "w/$default3d", StringComparison.Ordinal))
        {
            int defaultMaterial = FindNamedMaterial(
                materials,
                "$default",
                StringComparison.Ordinal);
            if (defaultMaterial >= 0)
                return defaultMaterial;
        }

        int exact = FindNamedMaterial(materials, name, StringComparison.Ordinal);
        if (exact >= 0)
            return exact;
        int worldPrefixLength = name.StartsWith("wc/", StringComparison.Ordinal)
            ? 3
            : name.StartsWith("w/", StringComparison.Ordinal)
                ? 2
                : 0;
        if (worldPrefixLength != 0)
        {
            exact = FindNamedMaterial(
                materials,
                name[worldPrefixLength..],
                StringComparison.Ordinal);
            if (exact >= 0)
                return exact;
            name = name[worldPrefixLength..];
        }

        int caseInsensitive = FindNamedMaterial(
            materials,
            name,
            StringComparison.OrdinalIgnoreCase);
        if (caseInsensitive >= 0)
            return caseInsensitive;
        throw new NotSupportedException(
            $"Render surface row {surfaceIndex} material '{material.Info.Name}' does not match the collision material table.");
    }

    private static int FindNamedMaterial(
        IReadOnlyList<ClipMaterial> materials,
        string name,
        StringComparison comparison)
    {
        for (int index = 0; index < materials.Count; index++)
        {
            ClipMaterial material = materials[index] ??
                throw new InvalidDataException($"Collision material row {index} is null.");
            if (string.Equals(material.Name, name, comparison))
                return index;
        }
        return -1;
    }

    private static Vec3 UnpackSignedNormal(uint packed) => new()
    {
        X = SignExtend(packed & 0x7ff, 11) / 1023.0f,
        Y = SignExtend((packed >> 11) & 0x7ff, 11) / 1023.0f,
        Z = SignExtend((packed >> 22) & 0x3ff, 10) / 511.0f
    };

    private static int SignExtend(uint value, int bitCount)
    {
        int shift = 32 - bitCount;
        return ((int)value << shift) >> shift;
    }

    private static float ReadSingleBigEndian(ReadOnlySpan<byte> data, int offset)
    {
        float value = BinaryPrimitives.ReadSingleBigEndian(data[offset..]);
        if (!float.IsFinite(value))
            throw new InvalidDataException("A packed render vertex contains a non-finite scalar.");
        return value;
    }

    private static void WriteSingleLittleEndian(Span<byte> data, int offset, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("A render vertex contains a non-finite scalar.");
        BinaryPrimitives.WriteSingleLittleEndian(data[offset..], value == 0.0f ? 0.0f : value);
    }

    private static void WriteVec3LittleEndian(Span<byte> data, int offset, Vec3 value)
    {
        WriteSingleLittleEndian(data, offset, value.X);
        WriteSingleLittleEndian(data, offset + 4, value.Y);
        WriteSingleLittleEndian(data, offset + 8, value.Z);
    }

    private static Vec3 BoundsEndpoint(Bounds bounds, bool maximum, string description)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        RequireFinite(bounds.MidPoint, description);
        RequireFinite(bounds.HalfSize, description);
        if (bounds.HalfSize.X < 0 || bounds.HalfSize.Y < 0 || bounds.HalfSize.Z < 0)
            throw new InvalidDataException($"{description} has a negative half-size.");
        return maximum
            ? Add(bounds.MidPoint, bounds.HalfSize)
            : Subtract(bounds.MidPoint, bounds.HalfSize);
    }

    private static Vec3 ReadVec3(IReadOnlyList<float> values, string description)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != 3)
            throw new InvalidDataException($"{description} has {values.Count} components instead of 3.");
        Vec3 value = new() { X = values[0], Y = values[1], Z = values[2] };
        RequireFinite(value, description);
        return value;
    }

    private static Vec3 Add(Vec3 left, Vec3 right) => new()
    {
        X = left.X + right.X,
        Y = left.Y + right.Y,
        Z = left.Z + right.Z
    };

    private static Vec3 Subtract(Vec3 left, Vec3 right) => new()
    {
        X = left.X - right.X,
        Y = left.Y - right.Y,
        Z = left.Z - right.Z
    };

    private static void ValidateDeclaredCount(long declared, int actual, string description)
    {
        if (declared != actual)
        {
            throw new InvalidDataException(
                $"The {description} table declares {declared} rows but materializes {actual}.");
        }
    }

    private sealed class BoundsAccumulator
    {
        private float _minX = float.MaxValue;
        private float _minY = float.MaxValue;
        private float _minZ = float.MaxValue;
        private float _maxX = -float.MaxValue;
        private float _maxY = -float.MaxValue;
        private float _maxZ = -float.MaxValue;
        private bool _hasPoint;

        public void Add(Vec3 point)
        {
            RequireFinite(point, "Render bounds");
            _minX = MathF.Min(_minX, point.X);
            _minY = MathF.Min(_minY, point.Y);
            _minZ = MathF.Min(_minZ, point.Z);
            _maxX = MathF.Max(_maxX, point.X);
            _maxY = MathF.Max(_maxY, point.Y);
            _maxZ = MathF.Max(_maxZ, point.Z);
            _hasPoint = true;
        }

        public void Add(Bounds bounds)
        {
            ArgumentNullException.ThrowIfNull(bounds);
            Add(new Vec3
            {
                X = bounds.MidPoint.X - bounds.HalfSize.X,
                Y = bounds.MidPoint.Y - bounds.HalfSize.Y,
                Z = bounds.MidPoint.Z - bounds.HalfSize.Z
            });
            Add(new Vec3
            {
                X = bounds.MidPoint.X + bounds.HalfSize.X,
                Y = bounds.MidPoint.Y + bounds.HalfSize.Y,
                Z = bounds.MidPoint.Z + bounds.HalfSize.Z
            });
        }

        public Bounds ToBounds(string description)
        {
            if (!_hasPoint)
                throw new InvalidDataException($"{description} has no referenced vertices.");
            return new Bounds
            {
                MidPoint = new Vec3
                {
                    X = (_minX + _maxX) * 0.5f,
                    Y = (_minY + _maxY) * 0.5f,
                    Z = (_minZ + _maxZ) * 0.5f
                },
                HalfSize = new Vec3
                {
                    X = (_maxX - _minX) * 0.5f,
                    Y = (_maxY - _minY) * 0.5f,
                    Z = (_maxZ - _minZ) * 0.5f
                }
            };
        }
    }
}
