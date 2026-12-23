using IW4.Formats.Codecs.D3dbsp;
using System.Globalization;
using IW4.Game.Assets;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.FxMap;
using IW4.Game.Assets.GameMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.StringTable;
using IW4.Game.Assets.XModel;
using IW4.Formats.D3dbsp;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.D3dbsp;

public sealed record D3dbspLinkRequest(
    string InputPath,
    string AssetName,
    bool ForceFullbright,
    int FragmentProgramUploadCapacity,
    IReadOnlyList<XModelAsset> AvailableXModels)
{
    public bool WorldOnly { get; init; }
    public bool UseSourceMaterials { get; init; }
    public bool UseCompiledLighting { get; init; }
    public bool UseStaticModelCollisionTree { get; init; }
    public D3dbspStaticModelVisibility? StaticModelVisibility { get; init; }
    public IReadOnlyDictionary<string, XModelAsset[]> StaticModelRenderParts { get; init; } =
        new Dictionary<string, XModelAsset[]>(StringComparer.Ordinal);
    public IReadOnlySet<string> StaticScriptModelNames { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public IReadOnlyList<MaterialAsset> AvailableMaterials { get; init; } = [];
    public IReadOnlyDictionary<AssetKey, GfxImageAsset> AvailableImages { get; init; } =
        new Dictionary<AssetKey, GfxImageAsset>();
    // Conservative displacement on each axis, weighted by the render vertex red channel.
    public IReadOnlyDictionary<string, float> MaterialDisplacements { get; init; } =
        new Dictionary<string, float>(StringComparer.Ordinal);
    public IReadOnlyList<GfxLightmapArray> Lightmaps { get; init; } = [];
    public GfxImageAsset? OutdoorImage { get; init; }
    public IReadOnlyList<float> OutdoorLookupMatrix { get; init; } = [];
    public IReadOnlyList<GfxSky>? SourceSkies { get; init; }
    public Sunflare? SourceSun { get; init; }
    public byte[]? SourceEntities { get; init; }
    public IReadOnlySet<string> RuntimeEntityPropertiesToRemove { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlyList<IReadOnlyList<DynEntityDef>>? DynamicEntityDefinitions
    {
        get;
        init;
    }
}

public sealed class D3dbspLinkResult
{
    internal D3dbspLinkResult(
        IReadOnlyList<BaseAsset> roots,
        IReadOnlyList<BaseAsset> nestedAssets,
        IReadOnlyList<BaseAsset> dependencyReferences,
        uint checksum,
        int discardedLightByteCount)
    {
        Roots = roots;
        NestedAssets = nestedAssets;
        DependencyReferences = dependencyReferences;
        Checksum = checksum;
        DiscardedLightByteCount = discardedLightByteCount;
    }

    /// <summary>The five top-level ColMapMp, ComMap, GameMapMp, FxMap, and GfxMap definitions.</summary>
    public IReadOnlyList<BaseAsset> Roots { get; }
    /// <summary>MapEnts and any owned lightmap-image providers.</summary>
    public IReadOnlyList<BaseAsset> NestedAssets { get; }
    public IReadOnlyList<BaseAsset> DependencyReferences { get; }
    public uint Checksum { get; }
    public int DiscardedLightByteCount { get; }
}

public static class D3dbspAssetLinker
{
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> ReadEntities(ReadOnlySpan<byte> sourceEntities) =>
        D3dbspMapEntsCodec.DecodeEntities(sourceEntities);

    public static IReadOnlyList<string> ReadNamedEntityModelNames(ReadOnlySpan<byte> sourceEntities) =>
        D3dbspMapEntsCodec.DecodeNamedEntityModelNames(sourceEntities);

    public static byte[] AppendSpawnPointCopies(ReadOnlySpan<byte> sourceEntities,
        Func<IReadOnlyList<IReadOnlyDictionary<string, string>>, IReadOnlyList<(int SourceIndex, string Classname)>> select) =>
        D3dbspMapEntsCodec.AppendSpawnPointCopies(sourceEntities, select);

    public static byte[] RewriteEntityPropertyValues(ReadOnlySpan<byte> sourceEntities,
        Func<IReadOnlyDictionary<string, string>, string, string, string> rewrite) =>
        D3dbspMapEntsCodec.RewriteEntityPropertyValues(sourceEntities, rewrite);

    public static Vec3 StaticModelAngles(IReadOnlyList<Vec3> axis, int index) =>
        D3dbspMapEntsCodec.StaticModelAngles(axis, index, positiveRange: true);

    public static byte[] FilterEntities(ReadOnlySpan<byte> sourceEntities,
        Func<IReadOnlyList<IReadOnlyDictionary<string, string>>, IReadOnlyList<bool>> retain) =>
        D3dbspMapEntsCodec.FilterEntities(sourceEntities, retain);

    public static MapEntsAsset CreateMapEnts(
        string assetName, ReadOnlySpan<byte> sourceEntities,
        ClipMapAsset collision, int sunPrimaryLightIndex, string modelNamePrefix = "",
        IReadOnlySet<string>? unprefixedModelNames = null)
    {
        ArgumentNullException.ThrowIfNull(collision);
        ValidateAssetName(assetName);
        var stages = D3dbspMapEntsCodec.DecodeStages(sourceEntities, sunPrimaryLightIndex);
        var (text, triggers) = D3dbspMapEntsCodec.DecodeMapTriggers(sourceEntities,
            collision.CModels, collision.LeafBrushNodes, collision.Brushes,
            collision.BrushBounds, collision.BrushContents, modelNamePrefix: modelNamePrefix,
            unprefixedModelNames: unprefixedModelNames);
        return new MapEntsAsset
        {
            Name = assetName, EntityStringBytes = text, NumEntityChars = text.Length,
            Trigger = triggers, Stages = stages, StageCount = checked((byte)stages.Count)
        };
    }

    public static string GetWorldMaterialName(string sourceName) =>
        AssetKey.FromDefinition(CreateMaterialReference(sourceName, 0)).NormalizedName;

    public static IReadOnlyList<string> ReadWorldMaterialNames(string bspPath) =>
        Array.AsReadOnly(D3dbspFile.Read(bspPath).GetRenderMaterialNames()
            .Select(GetWorldMaterialName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray());

    public static (IReadOnlyList<string> Materials, IReadOnlyList<string> PhysPresets)
        ReadGlassDependencyNames(D3dbspFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        int brushCount = GetElementCount(file.GetRequiredData(D3dbspLumpType.Brushes), 4, "collision brush");
        int glassCellCount = checked(GetElementCount(file.GetRequiredData(D3dbspLumpType.Cells), 112, "render cell") + 1);
        FxGlassSystem glass = D3dbspGlassCodec.Decode(
            file.GetOptionalData(D3dbspLumpType.Glass), brushCount, glassCellCount).Fx;
        string[] materials = glass.Defs
            .SelectMany(definition => new[] { definition.Material, definition.MaterialShattered })
            .OfType<MaterialAsset>()
            .Select(material => AssetKey.FromDefinition(material).NormalizedName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        string[] presets = glass.Defs
            .Select(definition => definition.PhysPreset)
            .OfType<PhysPresetAsset>()
            .Select(preset => AssetKey.FromDefinition(preset).NormalizedName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return (Array.AsReadOnly(materials), Array.AsReadOnly(presets));
    }

    public static D3dbspLinkResult Link(D3dbspLinkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string inputPath = request.InputPath;
        string assetName = request.AssetName;
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ValidateAssetName(assetName);
        ArgumentNullException.ThrowIfNull(request.AvailableXModels);
        ArgumentNullException.ThrowIfNull(request.AvailableMaterials);
        ArgumentNullException.ThrowIfNull(request.AvailableImages);
        ArgumentNullException.ThrowIfNull(request.StaticScriptModelNames);
        ArgumentNullException.ThrowIfNull(request.RuntimeEntityPropertiesToRemove);
        if (request.StaticScriptModelNames.Count != 0 && (!request.WorldOnly || !request.UseSourceMaterials))
            throw new ArgumentException("Static script-model selection requires world-only source-material linking.", nameof(request));
        ValidateSuppliedLighting(request);
        bool forceFullbright = request.ForceFullbright ||
            (request.WorldOnly && request.Lightmaps.Count == 0 && !request.UseCompiledLighting);
        IReadOnlyList<IReadOnlyList<DynEntityDef>> dynamicEntityDefinitions =
            FreezeDynamicEntityDefinitions(request.DynamicEntityDefinitions);
        ushort[] dynamicEntityCounts = dynamicEntityDefinitions
            .Select(definitions => checked((ushort)definitions.Count))
            .ToArray();
        if (request.FragmentProgramUploadCapacity <= 0 ||
            request.FragmentProgramUploadCapacity > int.MaxValue - 0x1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.FragmentProgramUploadCapacity),
                request.FragmentProgramUploadCapacity,
                "Fragment-program upload capacity must be positive and leave room for the additional 0x1000-byte arena reservation.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(inputPath);
        D3dbspFile file = D3dbspFile.Read(path);
        cancellationToken.ThrowIfCancellationRequested();
        uint checksum = CalculateChecksum(path);

        ComWorldAsset comWorld = D3dbspPrimaryLightCodec.DecodeComWorld(
            assetName,
            file.GetRequiredData(D3dbspLumpType.PrimaryLights));
        int sunPrimaryLightIndex = D3dbspPrimaryLightCodec.GetLastSunPrimaryLightIndex(
            comWorld.PrimaryLights);

        ReadOnlySpan<byte> entityLump = request.SourceEntities is { } rewrittenEntities
            ? rewrittenEntities : file.GetRequiredData(D3dbspLumpType.Entities);
        byte[] sourceEntities = D3dbspMapEntsCodec.RemoveEntityProperties(
            entityLump, request.RuntimeEntityPropertiesToRemove);
        int discardedLightByteCount = ValidateSourceProfile(
            file,
            forceFullbright);
        IReadOnlyList<GfxLightmapArray> lightmaps = request.Lightmaps.Count != 0
            ? request.Lightmaps
            : forceFullbright
                ? []
                : D3dbspImageCodec.DecodeLightBytes(
                    file.GetOptionalData(D3dbspLumpType.LightBytes));
        if (request.UseCompiledLighting && lightmaps.Count == 0)
            throw new InvalidDataException("Compiled lighting was requested, but the BSP contains no lightmap arrays.");
        (
            IReadOnlyList<GfxImageAsset?> reflectionProbeImages,
            IReadOnlyList<GfxReflectionProbe> reflectionProbeOrigins) =
                D3dbspImageCodec.DecodeReflectionProbes(
                    file.GetOptionalData(D3dbspLumpType.ReflectionProbes));
        IReadOnlyList<Stage> stages = D3dbspMapEntsCodec.DecodeStages(
            sourceEntities,
            sunPrimaryLightIndex);
        IReadOnlyList<D3dbspStaticModelEntity> staticModelEntities = request.WorldOnly && !request.UseSourceMaterials
            ? []
            : D3dbspMapEntsCodec.DecodeStaticModels(
                sourceEntities,
                sunPrimaryLightIndex,
                request.StaticScriptModelNames);
        (
            IReadOnlyList<GfxStaticModelInst> gfxStaticModelInstances,
            IReadOnlyList<GfxStaticModelDrawInst> gfxStaticModelDrawInstances,
            int[]? staticModelDrawStarts,
            IReadOnlyList<ClipStaticModel> clipStaticModels,
            IReadOnlyList<SModelAabbNode> clipStaticModelNodes,
            IReadOnlyList<XModelAsset> xmodelReferences) =
                BuildStaticModels(
                    staticModelEntities,
                    request.AvailableXModels,
                    request.StaticModelRenderParts,
                    reflectionProbeOrigins,
                    comWorld.PrimaryLightCount,
                    request.UseStaticModelCollisionTree,
                    request.StaticModelVisibility?.PlacementBounds);

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<CPlane> planes = D3dbspCollisionCodec.DecodePlanes(
            file.GetRequiredData(D3dbspLumpType.Planes));
        IReadOnlyList<ClipMaterial> clipMaterials = D3dbspCollisionCodec.DecodeMaterials(
            file.GetRequiredData(D3dbspLumpType.Materials));
        // Preserve collision material indices and surface order. World-only
        // defaults to one native material unless source surface names are requested.
        MaterialAsset[] renderMaterials = request.WorldOnly && !request.UseSourceMaterials
            ? Enumerable.Repeat(CreateMaterialReference("$default", 0), clipMaterials.Count)
                .ToArray()
            : clipMaterials
                .Select((material, index) => CreateMaterialReference(material.Name, index))
                .ToArray();
        Dictionary<AssetKey, MaterialAsset> availableMaterials = request.AvailableMaterials
            .ToDictionary(AssetKey.FromDefinition);
        if (request.UseSourceMaterials)
        {
            for (int index = 0; index < renderMaterials.Length; index++)
            {
                // Custom source materials need not use the retail w/ or wc/ prefixes.
                // Keep the special 3D default and existing native-name lookup first.
                if (availableMaterials.TryGetValue(
                    AssetKey.FromDefinition(renderMaterials[index]),
                    out MaterialAsset? material) ||
                    clipMaterials[index].Name is { } sourceName && sourceName != "$default" && availableMaterials.TryGetValue(
                        new AssetKey(new CanonicalAssetFamily(XAssetType.Material), sourceName),
                        out material))
                {
                    renderMaterials[index] = material;
                }
            }
        }
        IReadOnlyList<byte> brushEdges = D3dbspCollisionCodec.DecodeBrushEdges(
            file.GetOptionalData(D3dbspLumpType.BrushEdges));
        IReadOnlyList<ushort> leafBrushes = D3dbspCollisionCodec.DecodeLeafBrushes(
            file.GetOptionalData(D3dbspLumpType.LeafBrushes));
        IReadOnlyList<uint> leafSurfaces = D3dbspCollisionCodec.DecodeLeafSurfaces(
            file.GetOptionalData(D3dbspLumpType.LeafSurfaces));
        IReadOnlyList<IW4.Game.Math.Vec3> collisionVerts =
            D3dbspCollisionCodec.DecodeCollisionVerts(
                file.GetOptionalData(D3dbspLumpType.CollisionVerts));
        IReadOnlyList<ushort> collisionTriIndices =
            D3dbspCollisionCodec.DecodeCollisionTris(
                file.GetOptionalData(D3dbspLumpType.CollisionTris));
        IReadOnlyList<byte> triEdgeIsWalkable =
            D3dbspCollisionCodec.DecodeCollisionEdgeWalkable(
                file.GetOptionalData(D3dbspLumpType.CollisionEdgeWalkable));
        IReadOnlyList<CollisionBorder> borders =
            D3dbspCollisionCodec.DecodeCollisionBorders(
                file.GetOptionalData(D3dbspLumpType.CollisionBorders));
        IReadOnlyList<CollisionAabbTree> collisionAabbs =
            D3dbspCollisionCodec.DecodeCollisionAabbs(
                file.GetOptionalData(D3dbspLumpType.CollisionAabbs));
        IReadOnlyList<CollisionPartition> partitions =
            D3dbspCollisionCodec.DecodeCollisionPartitions(
                file.GetOptionalData(D3dbspLumpType.CollisionPartitions),
                borders,
                collisionTriIndices.Count / 3);

        ReadOnlySpan<byte> diskBrushes = file.GetRequiredData(D3dbspLumpType.Brushes);
        int brushCount = GetElementCount(diskBrushes, 4, "collision brush");
        if (brushCount > ushort.MaxValue)
            throw new InvalidDataException("The collision brush count exceeds the IW4 ushort range.");
        int glassCellCount = checked(GetElementCount(file.GetRequiredData(D3dbspLumpType.Cells), 112, "render cell") + 1);
        (FxGlassSystem glassSystem, GGlassData gameGlass, ushort[] glassBrushIndices) =
            D3dbspGlassCodec.Decode(file.GetOptionalData(D3dbspLumpType.Glass), brushCount, glassCellCount);
        cancellationToken.ThrowIfCancellationRequested();
        var brushGraph = D3dbspCollisionCodec.DecodeBrushes(
            diskBrushes,
            file.GetRequiredData(D3dbspLumpType.BrushSides),
            file.GetRequiredData(D3dbspLumpType.BrushSideEdgeCounts),
            brushEdges,
            planes,
            clipMaterials,
            glassBrushIndices);
        var leafGraph = D3dbspCollisionCodec.DecodeLeafGraph(
            file.GetRequiredData(D3dbspLumpType.Leafs),
            file.GetRequiredData(D3dbspLumpType.Models),
            leafBrushes,
            brushGraph.BrushBounds,
            brushGraph.BrushContents,
            collisionAabbs,
            clipMaterials);

        (byte[] entityString, MapTriggers mapTriggers) =
            D3dbspMapEntsCodec.DecodeMapTriggers(
                sourceEntities,
                leafGraph.CModels,
                leafGraph.LeafBrushNodes,
                brushGraph.Brushes,
                brushGraph.BrushBounds,
                brushGraph.BrushContents,
                omitNamedModelEntities: request.WorldOnly);
        var mapEnts = new MapEntsAsset
        {
            Name = assetName,
            EntityStringBytes = entityString,
            NumEntityChars = entityString.Length,
            Trigger = mapTriggers,
            Stages = stages,
            StageCount = checked((byte)stages.Count),
            Pad29To2B = [0, 0, 0]
        };

        var clipMap = new ClipMapAsset
        {
            SerializedType = XAssetType.ColMapMp,
            Name = assetName,
            IsInUse = 0,
            SerializedIsInUse = 0,
            PlaneCount = planes.Count,
            Planes = planes,
            NumStaticModels = clipStaticModels.Count,
            StaticModelList = clipStaticModels,
            NumMaterials = clipMaterials.Count,
            Materials = clipMaterials,
            NumBrushSides = brushGraph.BrushSides.Count,
            BrushSides = brushGraph.BrushSides,
            NumBrushEdges = brushEdges.Count,
            BrushEdges = brushEdges,
            NumNodes = GetElementCount(
                file.GetRequiredData(D3dbspLumpType.Nodes),
                36,
                "collision node"),
            Nodes = D3dbspCollisionCodec.DecodeNodes(
                file.GetRequiredData(D3dbspLumpType.Nodes),
                planes),
            NumLeafs = leafGraph.Leafs.Count,
            Leafs = leafGraph.Leafs,
            LeafBrushNodesCount = leafGraph.LeafBrushNodes.Count,
            LeafBrushNodes = leafGraph.LeafBrushNodes,
            NumLeafBrushes = leafBrushes.Count,
            LeafBrushes = leafBrushes,
            NumLeafSurfaces = leafSurfaces.Count,
            LeafSurfaces = leafSurfaces,
            VertCount = collisionVerts.Count,
            Verts = collisionVerts,
            TriCount = collisionTriIndices.Count / 3,
            TriIndices = collisionTriIndices,
            TriEdgeIsWalkable = triEdgeIsWalkable,
            BorderCount = borders.Count,
            Borders = borders,
            PartitionCount = partitions.Count,
            Partitions = partitions,
            AabbTreeCount = collisionAabbs.Count,
            AabbTrees = collisionAabbs,
            NumSubModels = leafGraph.CModels.Count,
            CModels = leafGraph.CModels,
            NumBrushes = checked((ushort)brushCount),
            Brushes = brushGraph.Brushes,
            BrushBounds = brushGraph.BrushBounds,
            BrushContents = brushGraph.BrushContents,
            MapEnts = mapEnts,
            // IW4's point-trace path always starts at static-model tree node zero,
            // even when the map has no static models.
            SModelNodeCount = checked((ushort)clipStaticModelNodes.Count),
            SModelNodes = clipStaticModelNodes,
            DynEntCount = dynamicEntityCounts,
            DynEntDefListPointers = new XPointer<DynEntityDef[]>[(int)DynEntityDrawType.Count],
            DynEntDefList = dynamicEntityDefinitions,
            DynEntPoseListPointers = new XPointer<DynEntityPose[]>[(int)DynEntityDrawType.Count],
            DynEntPoseList = EmptyDynamicLists<DynEntityPose>(),
            DynEntClientListPointers = new XPointer<DynEntityClient[]>[(int)DynEntityDrawType.Count],
            DynEntClientList = EmptyDynamicLists<DynEntityClient>(),
            DynEntCollListPointers = new XPointer<DynEntityColl[]>[(int)DynEntityDrawType.Count],
            DynEntCollList = EmptyDynamicLists<DynEntityColl>(),
            Checksum = checksum,
            PadD0ToFF = new byte[0x30]
        };

        cancellationToken.ThrowIfCancellationRequested();
        bool hasLightRegions = file.HasLump(D3dbspLumpType.LightRegions);
        GfxLightGrid lightGrid = D3dbspLightingCodec.DecodeLightGrid(
            file.GetRequiredData(D3dbspLumpType.LightGridHeader),
            file.GetOptionalData(D3dbspLumpType.LightGridRows),
            file.GetOptionalData(D3dbspLumpType.LightGridEntries),
            file.GetOptionalData(D3dbspLumpType.LightGridColors),
            checked((uint)sunPrimaryLightIndex),
            hasLightRegions);
        IReadOnlyList<GfxLightRegion> lightRegions =
            D3dbspLightingCodec.DecodeLightRegions(
                file.GetOptionalData(D3dbspLumpType.LightRegions),
                file.GetOptionalData(D3dbspLumpType.LightRegionHulls),
                file.GetOptionalData(D3dbspLumpType.LightRegionAxes),
                comWorld.PrimaryLightCount,
                hasLightRegions);
        cancellationToken.ThrowIfCancellationRequested();
        GfxWorldAsset gfxWorld = D3dbspGfxCodec.DecodeWorld(
            assetName,
            file,
            renderMaterials,
            comWorld.PrimaryLightCount,
            sunPrimaryLightIndex,
            request.FragmentProgramUploadCapacity,
            checksum,
            lightGrid,
            lightRegions,
            lightmaps,
            reflectionProbeImages,
            reflectionProbeOrigins,
            gfxStaticModelInstances,
            gfxStaticModelDrawInstances,
            name => availableMaterials.GetValueOrDefault(AssetKey.FromWireName(new(XAssetType.Material), name)),
            name => request.AvailableImages.GetValueOrDefault(AssetKey.FromWireName(new(XAssetType.Image), name)),
            dynamicEntityCounts,
            useSourceMaterials: request.UseSourceMaterials,
            outdoorImage: request.OutdoorImage,
            outdoorLookupMatrix: request.OutdoorLookupMatrix,
            materialDisplacements: request.MaterialDisplacements,
            staticModelDrawStarts: staticModelDrawStarts,
            staticModelVisibility: request.StaticModelVisibility,
            sourceSkies: request.SourceSkies,
            sourceSun: request.SourceSun);

        cancellationToken.ThrowIfCancellationRequested();
        var fxWorld = new FxWorldAsset
        {
            Name = assetName,
            GlassSystem = glassSystem
        };
        var gameWorld = new GameWorldMpAsset
        {
            Name = assetName,
            GlassData = gameGlass
        };

        BaseAsset[] roots =
        [
            clipMap,
            comWorld,
            gameWorld,
            fxWorld,
            gfxWorld
        ];
        BaseAsset[] ownedMapImages = gfxWorld.WorldDraw.Lightmaps
            .SelectMany(lightmap => new[] { lightmap.Primary, lightmap.Secondary })
            .OfType<GfxImageAsset>()
            .Where(image => image.Name is { Length: > 0 } name && name[0] != ',')
            .Cast<BaseAsset>()
            .Concat(gfxWorld.WorldDraw.ReflectionProbeImages
                .OfType<GfxImageAsset>()
                .Where(image => image.Name is { Length: > 0 } name && name[0] != ','))
            .Concat(new[] { gfxWorld.OutdoorImage }.OfType<GfxImageAsset>())
            .Concat(gfxWorld.Skies.Select(sky => sky.SkyImage).OfType<GfxImageAsset>()
                .Where(image => image.Name is { Length: > 0 } name && name[0] != ','))
            .DistinctBy(asset => (asset.SerializedAssetType, asset.SerializedAssetName))
            .ToArray();
        // Collision-only material rows remain in the clip map without adding
        // rendering dependencies for names that have no Material asset.
        BaseAsset[] dependencies = gfxWorld.Dpvs.Surfaces
            .Select(surface => surface.Material)
            .OfType<MaterialAsset>()
            .Cast<BaseAsset>()
            .Concat(gfxWorld.WorldDraw.ReflectionProbeImages
                .OfType<GfxImageAsset>()
                .Where(image => image.Name is { Length: > 0 } name && name[0] == ','))
            .Concat(gfxWorld.WorldDraw.Lightmaps.SelectMany(lightmap =>
                new[] { lightmap.Primary, lightmap.Secondary }
                    .OfType<GfxImageAsset>()
                    .Where(image => image.Name is { Length: > 0 } name && name[0] == ',')))
            .Concat(new BaseAsset?[] { gfxWorld.Sun.SpriteMaterial, gfxWorld.Sun.FlareMaterial }
                .OfType<BaseAsset>())
            .Concat(xmodelReferences)
            .Concat(glassSystem.Defs.SelectMany(definition =>
                new BaseAsset?[] { definition.Material, definition.MaterialShattered, definition.PhysPreset })
                .OfType<BaseAsset>())
            .Concat(EnumerateDynamicEntityDependencies(dynamicEntityDefinitions))
            .DistinctBy(asset => (asset.SerializedAssetType, asset.SerializedAssetName))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new D3dbspLinkResult(
            Array.AsReadOnly(roots),
            Array.AsReadOnly<BaseAsset>([mapEnts, .. ownedMapImages]),
            Array.AsReadOnly(dependencies),
            checksum,
            discardedLightByteCount);
    }

    /// <summary>
    /// Creates the sparse PS3 deathmatch configstring baseline that can be
    /// proven from a compiled map alone. Runtime gamestate initialization fills
    /// the remaining configstrings.
    /// </summary>
    public static StringTableAsset CreatePs3DmConfigStringBaseline(
        string assetName,
        uint checksum) => CreatePs3ConfigStringBaseline(assetName, checksum, "dm");

    public static StringTableAsset CreatePs3ConfigStringBaseline(
        string assetName, uint checksum, string gameType)
    {
        ValidateAssetName(assetName);
        if (gameType is not ("dm" or "war" or "dom" or "sd"))
            throw new ArgumentException($"Unsupported PS3 configstring game type '{gameType}'.", nameof(gameType));
        string mapName = Path.GetFileNameWithoutExtension(
            assetName.Replace('\\', '/'));
        if (mapName.Length == 0)
        {
            throw new InvalidDataException(
                $"Map asset name '{assetName}' has no basename for its PS3 configstring table.");
        }

        string signedChecksum = unchecked((int)checksum).ToString(
            CultureInfo.InvariantCulture);
        return new StringTableAsset
        {
            Name = $"mp/configstrings/configstrings_ps3_{mapName}_{gameType}.csv",
            ColumnCount = 2,
            RowCount = 2,
            Cells =
            [
                CreateStringTableCell("111"),
                CreateStringTableCell("mapcrc"),
                CreateStringTableCell("311"),
                CreateStringTableCell(signedChecksum)
            ]
        };
    }

    /// <summary>
    /// Refreshes only the two map-derived rows in an existing PS3 deathmatch
    /// configstring baseline. All other rows and their stored hashes are kept.
    /// </summary>
    public static StringTableAsset RefreshPs3DmConfigStringBaseline(
        StringTableAsset source,
        string assetName,
        uint checksum)
    {
        ArgumentNullException.ThrowIfNull(source);
        StringTableAsset generated = CreatePs3DmConfigStringBaseline(
            assetName,
            checksum);
        if (AssetKey.FromDefinition(source) != AssetKey.FromDefinition(generated))
        {
            throw new InvalidDataException(
                $"StringTable '{source.Name}' is not the PS3 deathmatch configstring baseline for '{assetName}'.");
        }
        if (source.ColumnCount != 2 || source.RowCount < 0)
        {
            throw new InvalidDataException(
                $"Configstring StringTable '{source.Name}' must have two columns and a non-negative row count.");
        }

        long expectedCellCount = (long)source.RowCount * source.ColumnCount;
        if (expectedCellCount != source.Cells.Count)
        {
            throw new InvalidDataException(
                $"Configstring StringTable '{source.Name}' declares {source.RowCount} rows but contains {source.Cells.Count} cells.");
        }

        var rows = new SortedDictionary<int, (StringTableCell Index, StringTableCell Value)>();
        int previousIndex = -1;
        for (int row = 0; row < source.RowCount; row++)
        {
            int offset = checked(row * source.ColumnCount);
            StringTableCell indexCell = source.Cells[offset]
                ?? throw new InvalidDataException(
                    $"Configstring StringTable '{source.Name}' row {row} has no index cell.");
            StringTableCell valueCell = source.Cells[offset + 1]
                ?? throw new InvalidDataException(
                    $"Configstring StringTable '{source.Name}' row {row} has no value cell.");
            if (!int.TryParse(
                    indexCell.String,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int configStringIndex) ||
                configStringIndex < 0 ||
                configStringIndex <= previousIndex)
            {
                throw new InvalidDataException(
                    $"Configstring StringTable '{source.Name}' row {row} does not contain a strictly increasing non-negative index.");
            }

            rows.Add(configStringIndex, (indexCell, valueCell));
            previousIndex = configStringIndex;
        }

        if (rows.TryGetValue(111, out var mapCrcName) &&
            !string.Equals(
                mapCrcName.Value.String,
                "mapcrc",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Configstring StringTable '{source.Name}' assigns index 111 to '{mapCrcName.Value.String}', not mapcrc.");
        }

        rows[111] = (generated.Cells[0], generated.Cells[1]);
        rows[311] = (generated.Cells[2], generated.Cells[3]);
        StringTableCell[] cells = rows.Values
            .SelectMany(row => new[]
            {
                CloneStringTableCell(row.Index),
                CloneStringTableCell(row.Value)
            })
            .ToArray();
        return new StringTableAsset
        {
            Name = source.Name,
            ColumnCount = 2,
            RowCount = rows.Count,
            Cells = Array.AsReadOnly(cells)
        };
    }

    private static StringTableCell CreateStringTableCell(string value)
    {
        foreach (char character in value)
        {
            if (character > 0x7f)
            {
                throw new InvalidDataException(
                    $"PS3 configstring value '{value}' contains a non-ASCII character.");
            }
        }

        return new StringTableCell
        {
            String = value,
            Hash = StringTableCell.CalculateHash(value)
        };
    }

    private static StringTableCell CloneStringTableCell(StringTableCell source) =>
        new()
        {
            String = source.String,
            Hash = source.Hash
        };

    private static IReadOnlyList<IReadOnlyList<T>> EmptyDynamicLists<T>() =>
        Array.AsReadOnly<IReadOnlyList<T>>(
            [Array.Empty<T>(), Array.Empty<T>()]);

    private static IReadOnlyList<IReadOnlyList<DynEntityDef>>
        FreezeDynamicEntityDefinitions(
            IReadOnlyList<IReadOnlyList<DynEntityDef>>? source)
    {
        if (source is null)
            return EmptyDynamicLists<DynEntityDef>();
        if (source.Count != (int)DynEntityDrawType.Count)
        {
            throw new InvalidDataException(
                "The IW4 dynamic-entity definition table must contain model and brush lists.");
        }

        var result = new IReadOnlyList<DynEntityDef>[(int)DynEntityDrawType.Count];
        for (int listIndex = 0; listIndex < result.Length; listIndex++)
        {
            IReadOnlyList<DynEntityDef> definitions = source[listIndex] ??
                throw new InvalidDataException(
                    $"The IW4 dynamic-entity definition list {listIndex} is null.");
            if (definitions.Count > ushort.MaxValue)
            {
                throw new InvalidDataException(
                    $"The IW4 dynamic-entity definition list {listIndex} exceeds the ushort count range.");
            }

            DynEntityDef[] rows = definitions.ToArray();
            for (int definitionIndex = 0; definitionIndex < rows.Length; definitionIndex++)
            {
                if (rows[definitionIndex] is null)
                {
                    throw new InvalidDataException(
                        $"The IW4 dynamic-entity definition list {listIndex} contains a null row at {definitionIndex}.");
                }
            }
            result[listIndex] = Array.AsReadOnly(rows);
        }
        return Array.AsReadOnly(result);
    }

    private static IEnumerable<BaseAsset> EnumerateDynamicEntityDependencies(
        IReadOnlyList<IReadOnlyList<DynEntityDef>> definitions)
    {
        foreach (DynEntityDef definition in definitions.SelectMany(list => list))
        {
            if (definition.XModel is not null)
                yield return definition.XModel;
            if (definition.DestroyFx is not null)
                yield return definition.DestroyFx;
            if (definition.PhysPreset is not null)
                yield return definition.PhysPreset;
        }
    }

    private static (
        IReadOnlyList<GfxStaticModelInst> GfxInstances,
        IReadOnlyList<GfxStaticModelDrawInst> GfxDrawInstances,
        int[]? DrawStarts,
        IReadOnlyList<ClipStaticModel> ClipModels,
        IReadOnlyList<SModelAabbNode> ClipNodes,
        IReadOnlyList<XModelAsset> XModelReferences) BuildStaticModels(
            IReadOnlyList<D3dbspStaticModelEntity> sourceModels,
            IReadOnlyList<XModelAsset> availableXModels,
            IReadOnlyDictionary<string, XModelAsset[]> renderParts,
            IReadOnlyList<GfxReflectionProbe> reflectionProbes,
            int primaryLightCount,
            bool useStaticModelCollisionTree,
            IReadOnlyList<Bounds>? placementBounds)
    {
        ArgumentNullException.ThrowIfNull(sourceModels);
        ArgumentNullException.ThrowIfNull(availableXModels);
        ArgumentNullException.ThrowIfNull(reflectionProbes);
        // DecodeStaticModels keeps the misc_model prefix ahead of any added script props.
        if (placementBounds is not null && placementBounds.Count != sourceModels.Count(model => !model.IsScriptModel))
            throw new InvalidDataException("Authored render bounds must match the static model placement count.");
        if (sourceModels.Count > ushort.MaxValue)
        {
            throw new InvalidDataException(
                $"The d3dbsp contains {sourceModels.Count} render static models; IW4's canonical " +
                $"one-node tree supports at most {ushort.MaxValue}.");
        }
        if (reflectionProbes.Count == 0 || reflectionProbes.Count > byte.MaxValue)
        {
            throw new InvalidDataException(
                "The reflection-probe origin table must contain the default probe and fit in one byte.");
        }

        Dictionary<AssetKey, XModelAsset> xmodelsByKey =
            IndexAvailableXModels(availableXModels);
        var sourceKeys = new AssetKey[sourceModels.Count];
        var missingNames = new Dictionary<AssetKey, string>();
        for (int index = 0; index < sourceModels.Count; index++)
        {
            D3dbspStaticModelEntity source = sourceModels[index] ??
                throw new InvalidDataException($"The d3dbsp static-model entity {index} is null.");
            AssetKey key = GetXModelKey(source.ModelName, $"static-model entity {index}");
            sourceKeys[index] = key;
            if (!xmodelsByKey.ContainsKey(key))
                missingNames.TryAdd(key, source.ModelName);
        }
        if (missingNames.Count != 0)
        {
            string names = string.Join(
                ", ",
                missingNames.Values
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .Select(name => $"'{name}'"));
            throw new InvalidDataException(
                "The d3dbsp references XModels that are not available as full definitions: " +
                names + ".");
        }

        var gfxInstances = new List<GfxStaticModelInst>(sourceModels.Count);
        var gfxDrawInstances = new List<GfxStaticModelDrawInst>(sourceModels.Count);
        int[]? drawStarts = renderParts.Count == 0 ? null : new int[sourceModels.Count + 1];
        var clipModels = new List<ClipStaticModel>(sourceModels.Count);
        var usedXModelKeys = new HashSet<AssetKey>();
        var xmodelReferences = new List<XModelAsset>();
        for (int index = 0; index < sourceModels.Count; index++)
        {
            D3dbspStaticModelEntity source = sourceModels[index];
            AssetKey key = sourceKeys[index];
            XModelAsset xmodel = xmodelsByKey[key];
            if (source.IsScriptModel && (xmodel.Flags & XModelFlags.GroundLighting) == 0)
            {
                source = source with
                {
                    Flags = source.Flags & ~GfxStaticModelDrawInstFlags.GroundLighting,
                    GroundLighting = new GfxColor(0)
                };
            }
            renderParts.TryGetValue(key.NormalizedName, out XModelAsset[]? parts);
            ValidateStaticModel(source, xmodel, index, primaryLightCount, reflectionProbes.Count,
                validateDrawLimit: parts is null);
            // Use the original model for placement, lighting and collision. Only its render rows are split.
            Bounds renderBounds = placementBounds is not null && !source.IsScriptModel
                ? placementBounds[index]
                : TransformBounds(xmodel.Bounds, source, $"Static model {index} render bounds");
            Vec3 lightingOrigin = source.LightingOrigin ?? renderBounds.MidPoint;
            var instance = new GfxStaticModelInst
            {
                Bounds = renderBounds,
                LightingOrigin = lightingOrigin
            };
            var placement = new GfxPackedPlacement
            {
                Origin = [source.Origin.X, source.Origin.Y, source.Origin.Z],
                PackedAxis = source.PackedAxis,
                Scale = source.Scale
            };
            ushort cull = source.CullDistance ?? CalculateCullDistance(xmodel, source.Scale, index);
            byte probe = source.ReflectionProbeIndex ?? SelectReflectionProbe(reflectionProbes, lightingOrigin, index);
            if (parts is not null)
            {
                if (parts.Length == 0 || gfxInstances.Count + parts.Length > ushort.MaxValue)
                    throw new InvalidDataException($"Invalid number of static draw parts for '{source.ModelName}'.");
                foreach (XModelAsset part in parts)
                {
                    ValidateStaticModel(source, part, index, primaryLightCount, reflectionProbes.Count);
                    AddDraw(part);
                }
            }
            else
            {
                AddDraw(xmodel);
            }
            if (drawStarts is not null)
                drawStarts[index + 1] = gfxDrawInstances.Count;

            void AddDraw(XModelAsset model)
            {
                gfxInstances.Add(instance);
                gfxDrawInstances.Add(new GfxStaticModelDrawInst
                {
                    Placement = placement, Model = model, CullDist = cull, ReflectionProbeIndex = probe,
                    PrimaryLightIndex = source.PrimaryLightIndex, Flags = source.Flags, GroundLighting = source.GroundLighting
                });
                AddReference(AssetKey.FromDefinition(model));
            }

            if (xmodel.CollLod != byte.MaxValue && xmodel.NumCollSurfs > 0)
                clipModels.Add(CreateClipStaticModel(source, xmodel, index));

            AddReference(key);
        }

        void AddReference(AssetKey key)
        {
            if (usedXModelKeys.Add(key))
                xmodelReferences.Add(new XModelAsset { Name = "," + key.NormalizedName });
        }
        if (gfxInstances.Count > ushort.MaxValue)
            throw new InvalidDataException($"Expanded static model count {gfxInstances.Count} exceeds the IW4 index range.");

        if (clipModels.Count > ushort.MaxValue)
        {
            throw new InvalidDataException(
                $"The d3dbsp contains {clipModels.Count} collision static models; IW4's canonical " +
                $"one-node tree supports at most {ushort.MaxValue}.");
        }

        IReadOnlyList<SModelAabbNode> clipNodes;
        if (useStaticModelCollisionTree && clipModels.Count > 0)
        {
            clipNodes = BuildStaticModelCollisionTree(clipModels);
        }
        else
        {
            clipNodes = [clipModels.Count == 0
                ? new SModelAabbNode()
                : new SModelAabbNode
                {
                    Bounds = UnionClipBounds(clipModels),
                    FirstChild = 0,
                    ChildCount = checked((ushort)clipModels.Count)
                }];
        }
        return (
            gfxInstances.AsReadOnly(),
            gfxDrawInstances.AsReadOnly(),
            drawStarts,
            clipModels.AsReadOnly(),
            clipNodes,
            xmodelReferences.AsReadOnly());
    }

    private static IReadOnlyList<SModelAabbNode> BuildStaticModelCollisionTree(
        List<ClipStaticModel> models)
    {
        const int leafSize = 8;
        const int maximumChildren = 8;
        // Native CM_PointTraceStaticModels_r (PS3 0x001D85AC) treats IDs
        // below the placement count as model spans. Higher IDs address the
        // node table after subtracting that count.
        var nodes = new List<SModelAabbNode> { new() };
        FillNode(0, 0, models.Count);
        return nodes.AsReadOnly();

        void FillNode(int nodeIndex, int start, int count)
        {
            Bounds bounds = TreeBounds(start, count);
            if (count <= leafSize)
            {
                nodes[nodeIndex] = new SModelAabbNode
                {
                    Bounds = bounds,
                    FirstChild = checked((ushort)start),
                    ChildCount = checked((ushort)count)
                };
                return;
            }

            Vec3 half = bounds.HalfSize;
            int axis = half.X >= half.Y && half.X >= half.Z ? 0 : half.Y >= half.Z ? 1 : 2;
            models.Sort(start, count, Comparer<ClipStaticModel>.Create((left, right) =>
                Component(left.Bounds.MidPoint, axis).CompareTo(Component(right.Bounds.MidPoint, axis))));
            int firstChild = nodes.Count;
            int childCount = System.Math.Min(maximumChildren, (count + leafSize - 1) / leafSize);
            if (models.Count + firstChild + childCount > ushort.MaxValue + 1)
                throw new InvalidDataException("The static-model collision tree exceeds IW4's child index range.");
            nodes[nodeIndex] = new SModelAabbNode
            {
                Bounds = bounds,
                FirstChild = checked((ushort)(models.Count + firstChild)),
                ChildCount = checked((ushort)childCount)
            };
            for (int child = 0; child < childCount; child++)
                nodes.Add(new SModelAabbNode());
            for (int child = 0; child < childCount; child++)
            {
                int lower = start + child * count / childCount;
                int upper = start + (child + 1) * count / childCount;
                FillNode(firstChild + child, lower, upper - lower);
            }
        }

        Bounds TreeBounds(int start, int count)
        {
            Span<double> minimum = stackalloc double[3];
            Span<double> maximum = stackalloc double[3];
            minimum.Fill(double.PositiveInfinity);
            maximum.Fill(double.NegativeInfinity);
            for (int index = start; index < start + count; index++)
            {
                Bounds bounds = models[index].Bounds;
                for (int axis = 0; axis < 3; axis++)
                {
                    double midpoint = Component(bounds.MidPoint, axis);
                    double halfSize = Component(bounds.HalfSize, axis);
                    minimum[axis] = System.Math.Min(minimum[axis], midpoint - halfSize);
                    maximum[axis] = System.Math.Max(maximum[axis], midpoint + halfSize);
                }
            }

            Span<float> center = stackalloc float[3];
            Span<float> radius = stackalloc float[3];
            for (int axis = 0; axis < 3; axis++)
            {
                center[axis] = (float)((minimum[axis] + maximum[axis]) * 0.5);
                double halfSize = System.Math.Max(center[axis] - minimum[axis], maximum[axis] - center[axis]);
                radius[axis] = (float)halfSize;
                if (radius[axis] < halfSize)
                    radius[axis] = MathF.BitIncrement(radius[axis]);
            }
            return new Bounds
            {
                MidPoint = new Vec3 { X = center[0], Y = center[1], Z = center[2] },
                HalfSize = new Vec3 { X = radius[0], Y = radius[1], Z = radius[2] }
            };
        }

        static float Component(Vec3 value, int axis) => axis switch
        {
            0 => value.X,
            1 => value.Y,
            _ => value.Z
        };
    }

    private static Dictionary<AssetKey, XModelAsset> IndexAvailableXModels(
        IReadOnlyList<XModelAsset> availableXModels)
    {
        var result = new Dictionary<AssetKey, XModelAsset>();
        for (int index = 0; index < availableXModels.Count; index++)
        {
            XModelAsset xmodel = availableXModels[index] ??
                throw new InvalidDataException($"Available XModel row {index} is null.");
            string name = xmodel.Name ??
                throw new InvalidDataException($"Available XModel row {index} has no name.");
            if (name.Length == 0 || name[0] == ',')
            {
                throw new InvalidDataException(
                    $"Available XModel row {index} '{name}' is a reference, not a full definition.");
            }

            AssetKey key = GetXModelKey(name, $"available XModel row {index}");
            if (!result.TryAdd(key, xmodel))
            {
                throw new InvalidDataException(
                    $"More than one full XModel definition is available for '{key.NormalizedName}'.");
            }
        }
        return result;
    }

    private static AssetKey GetXModelKey(string name, string description)
    {
        try
        {
            return AssetKey.FromWireName(
                CanonicalAssetFamily.FromSerializedType(XAssetType.XModel),
                name);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"The {description} has invalid XModel name '{name}'.",
                exception);
        }
    }

    private static void ValidateStaticModel(
        D3dbspStaticModelEntity source,
        XModelAsset xmodel,
        int index,
        int primaryLightCount,
        int reflectionProbeCount,
        bool validateDrawLimit = true)
    {
        if (source.Axis.Count != 3 || source.PackedAxis.Count != 3)
        {
            throw new InvalidDataException(
                $"Static model {index} must retain three axis and three packed-axis rows.");
        }
        RequireFinite(source.Origin, $"Static model {index} origin");
        foreach (Vec3 axis in source.Axis)
            RequireFinite(axis, $"Static model {index} axis");
        if (!float.IsFinite(source.Scale) || source.Scale <= 0.0f)
        {
            throw new InvalidDataException(
                $"Static model {index} has invalid scale {source.Scale}.");
        }
        if (primaryLightCount <= 0
            ? source.PrimaryLightIndex != 0
            : source.PrimaryLightIndex >= primaryLightCount)
        {
            throw new InvalidDataException(
                $"Static model {index} references primary light {source.PrimaryLightIndex}; " +
                $"the table has {primaryLightCount} rows.");
        }
        if (source.ReflectionProbeIndex is byte reflectionProbeIndex && reflectionProbeIndex >= reflectionProbeCount)
        {
            throw new InvalidDataException(
                $"Static model {index} references reflection probe {reflectionProbeIndex}; " +
                $"the table has {reflectionProbeCount} rows.");
        }

        bool usesGroundLighting =
            (source.Flags & GfxStaticModelDrawInstFlags.GroundLighting) != 0;
        if (usesGroundLighting != (source.GroundLighting.Packed != 0))
        {
            throw new InvalidDataException(
                $"Static model {index} has inconsistent ground-lighting flags and color.");
        }
        if (usesGroundLighting && (xmodel.Flags & XModelFlags.GroundLighting) == 0)
        {
            throw new InvalidDataException(
                $"Static model {index} uses ground lighting, but XModel '{xmodel.Name}' is not ground-lit.");
        }

        Bounds modelBounds = xmodel.Bounds ??
            throw new InvalidDataException($"XModel '{xmodel.Name}' has no render bounds.");
        ValidateBounds(modelBounds, $"XModel '{xmodel.Name}' render bounds");
        if (xmodel.NumLods == 0 || xmodel.NumLods > xmodel.Lods.Count)
        {
            throw new InvalidDataException(
                $"XModel '{xmodel.Name}' declares {xmodel.NumLods} active LODs but retains " +
                $"{xmodel.Lods.Count} rows.");
        }
        for (int lodIndex = 0; lodIndex < xmodel.NumLods; lodIndex++)
        {
            XModelLodInfo lod = xmodel.Lods[lodIndex] ??
                throw new InvalidDataException($"XModel '{xmodel.Name}' active LOD {lodIndex} is null.");
            if (validateDrawLimit && lod.NumSurfs > GfxStaticModelDrawInst.MaxLodSurfaceCount)
            {
                throw new InvalidDataException(
                    $"Static XModel '{xmodel.Name}' LOD {lodIndex} has {lod.NumSurfs} surfaces; " +
                    $"PS3 static draw tokens support at most {GfxStaticModelDrawInst.MaxLodSurfaceCount}.");
            }
        }
        XModelLodInfo terminalLod = xmodel.Lods[xmodel.NumLods - 1] ??
            throw new InvalidDataException(
                $"XModel '{xmodel.Name}' terminal active LOD is null.");
        if (!float.IsFinite(terminalLod.Dist) || terminalLod.Dist < 0.0f)
        {
            throw new InvalidDataException(
                $"XModel '{xmodel.Name}' has invalid terminal LOD distance {terminalLod.Dist}.");
        }
        if (xmodel.NumCollSurfs < 0 || xmodel.NumCollSurfs != xmodel.CollSurfs.Count)
        {
            throw new InvalidDataException(
                $"XModel '{xmodel.Name}' declares {xmodel.NumCollSurfs} collision surfaces but " +
                $"retains {xmodel.CollSurfs.Count} rows.");
        }
    }

    private static ushort CalculateCullDistance(
        XModelAsset xmodel,
        float scale,
        int staticModelIndex)
    {
        double distance = (double)xmodel.Lods[xmodel.NumLods - 1].Dist * scale;
        if (!double.IsFinite(distance) || distance < 0.0)
        {
            throw new InvalidDataException(
                $"Static model {staticModelIndex} has invalid scaled terminal LOD distance {distance}.");
        }
        return distance >= ushort.MaxValue
            ? ushort.MaxValue
            : (ushort)distance;
    }

    private static byte SelectReflectionProbe(
        IReadOnlyList<GfxReflectionProbe> probes,
        Vec3 lightingOrigin,
        int staticModelIndex)
    {
        if (probes.Count == 1)
            return 0;

        int nearestIndex = 1;
        double nearestDistance = double.PositiveInfinity;
        for (int index = 1; index < probes.Count; index++)
        {
            GfxReflectionProbe probe = probes[index] ??
                throw new InvalidDataException($"Reflection probe {index} is null.");
            if (!float.IsFinite(probe.OffsetX) ||
                !float.IsFinite(probe.OffsetY) ||
                !float.IsFinite(probe.OffsetZ))
            {
                throw new InvalidDataException(
                    $"Reflection probe {index} has a non-finite origin.");
            }
            double deltaX = (double)lightingOrigin.X - probe.OffsetX;
            double deltaY = (double)lightingOrigin.Y - probe.OffsetY;
            double deltaZ = (double)lightingOrigin.Z - probe.OffsetZ;
            double distance = deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ;
            if (distance < nearestDistance)
            {
                nearestIndex = index;
                nearestDistance = distance;
            }
        }
        if (!double.IsFinite(nearestDistance))
        {
            throw new InvalidDataException(
                $"Static model {staticModelIndex} has no usable reflection probe.");
        }
        return checked((byte)nearestIndex);
    }

    private static ClipStaticModel CreateClipStaticModel(
        D3dbspStaticModelEntity source,
        XModelAsset xmodel,
        int staticModelIndex)
    {
        XModelCollSurf firstCollisionSurface = xmodel.CollSurfs[0] ??
            throw new InvalidDataException(
                $"XModel '{xmodel.Name}' collision surface 0 is null.");
        Bounds collisionBounds = TransformBounds(
            firstCollisionSurface.Bounds,
            source,
            $"Static model {staticModelIndex} collision surface 0");
        for (int index = 1; index < xmodel.CollSurfs.Count; index++)
        {
            XModelCollSurf collisionSurface = xmodel.CollSurfs[index] ??
                throw new InvalidDataException(
                    $"XModel '{xmodel.Name}' collision surface {index} is null.");
            collisionBounds = UnionBounds(
                collisionBounds,
                TransformBounds(
                    collisionSurface.Bounds,
                    source,
                    $"Static model {staticModelIndex} collision surface {index}"));
        }

        float inverseScale = 1.0f / source.Scale;
        if (!float.IsFinite(inverseScale))
        {
            throw new InvalidDataException(
                $"Static model {staticModelIndex} scale {source.Scale} has no finite inverse.");
        }
        IReadOnlyList<Vec3> axis = source.Axis;
        return new ClipStaticModel
        {
            XModel = xmodel,
            Origin = source.Origin,
            InvScaledAxis =
            [
                new Vec3
                {
                    X = axis[0].X * inverseScale,
                    Y = axis[1].X * inverseScale,
                    Z = axis[2].X * inverseScale
                },
                new Vec3
                {
                    X = axis[0].Y * inverseScale,
                    Y = axis[1].Y * inverseScale,
                    Z = axis[2].Y * inverseScale
                },
                new Vec3
                {
                    X = axis[0].Z * inverseScale,
                    Y = axis[1].Z * inverseScale,
                    Z = axis[2].Z * inverseScale
                }
            ],
            Bounds = collisionBounds
        };
    }

    private static Bounds TransformBounds(
        Bounds sourceBounds,
        D3dbspStaticModelEntity placement,
        string description)
    {
        ValidateBounds(sourceBounds, description);
        Vec3 midpoint = sourceBounds.MidPoint;
        Vec3 halfSize = sourceBounds.HalfSize;
        Vec3 minimum = new()
        {
            X = float.PositiveInfinity,
            Y = float.PositiveInfinity,
            Z = float.PositiveInfinity
        };
        Vec3 maximum = new()
        {
            X = float.NegativeInfinity,
            Y = float.NegativeInfinity,
            Z = float.NegativeInfinity
        };
        for (int xSign = -1; xSign <= 1; xSign += 2)
        {
            for (int ySign = -1; ySign <= 1; ySign += 2)
            {
                for (int zSign = -1; zSign <= 1; zSign += 2)
                {
                    Vec3 local = new()
                    {
                        X = midpoint.X + xSign * halfSize.X,
                        Y = midpoint.Y + ySign * halfSize.Y,
                        Z = midpoint.Z + zSign * halfSize.Z
                    };
                    Vec3 transformed = TransformPoint(local, placement);
                    minimum.X = MathF.Min(minimum.X, transformed.X);
                    minimum.Y = MathF.Min(minimum.Y, transformed.Y);
                    minimum.Z = MathF.Min(minimum.Z, transformed.Z);
                    maximum.X = MathF.Max(maximum.X, transformed.X);
                    maximum.Y = MathF.Max(maximum.Y, transformed.Y);
                    maximum.Z = MathF.Max(maximum.Z, transformed.Z);
                }
            }
        }
        return BoundsFromEndpoints(minimum, maximum, description);
    }

    private static Vec3 TransformPoint(
        Vec3 local,
        D3dbspStaticModelEntity placement)
    {
        IReadOnlyList<Vec3> axis = placement.Axis;
        return new Vec3
        {
            X = RequireFinite(
                (float)(placement.Origin.X + (double)placement.Scale *
                    (local.X * axis[0].X + local.Y * axis[1].X + local.Z * axis[2].X)),
                "Static-model transformed X"),
            Y = RequireFinite(
                (float)(placement.Origin.Y + (double)placement.Scale *
                    (local.X * axis[0].Y + local.Y * axis[1].Y + local.Z * axis[2].Y)),
                "Static-model transformed Y"),
            Z = RequireFinite(
                (float)(placement.Origin.Z + (double)placement.Scale *
                    (local.X * axis[0].Z + local.Y * axis[1].Z + local.Z * axis[2].Z)),
                "Static-model transformed Z")
        };
    }

    private static Bounds UnionClipBounds(IReadOnlyList<ClipStaticModel> clipModels)
    {
        Bounds result = clipModels[0].Bounds;
        for (int index = 1; index < clipModels.Count; index++)
        {
            result = UnionBounds(result, clipModels[index].Bounds);
        }
        return result;
    }

    private static Bounds UnionBounds(Bounds left, Bounds right)
    {
        Vec3 leftMin = BoundsEndpoint(left, maximum: false);
        Vec3 leftMax = BoundsEndpoint(left, maximum: true);
        Vec3 rightMin = BoundsEndpoint(right, maximum: false);
        Vec3 rightMax = BoundsEndpoint(right, maximum: true);
        return BoundsFromEndpoints(
            new Vec3
            {
                X = MathF.Min(leftMin.X, rightMin.X),
                Y = MathF.Min(leftMin.Y, rightMin.Y),
                Z = MathF.Min(leftMin.Z, rightMin.Z)
            },
            new Vec3
            {
                X = MathF.Max(leftMax.X, rightMax.X),
                Y = MathF.Max(leftMax.Y, rightMax.Y),
                Z = MathF.Max(leftMax.Z, rightMax.Z)
            },
            "Static-model bounds union");
    }

    private static Bounds BoundsFromEndpoints(
        Vec3 minimum,
        Vec3 maximum,
        string description)
    {
        RequireFinite(minimum, description + " minimum");
        RequireFinite(maximum, description + " maximum");
        if (minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z)
            throw new InvalidDataException($"The {description} endpoints are inverted.");
        return new Bounds
        {
            MidPoint = new Vec3
            {
                X = RequireFinite((float)(((double)minimum.X + maximum.X) * 0.5), description),
                Y = RequireFinite((float)(((double)minimum.Y + maximum.Y) * 0.5), description),
                Z = RequireFinite((float)(((double)minimum.Z + maximum.Z) * 0.5), description)
            },
            HalfSize = new Vec3
            {
                X = RequireFinite((float)(((double)maximum.X - minimum.X) * 0.5), description),
                Y = RequireFinite((float)(((double)maximum.Y - minimum.Y) * 0.5), description),
                Z = RequireFinite((float)(((double)maximum.Z - minimum.Z) * 0.5), description)
            }
        };
    }

    private static Vec3 BoundsEndpoint(Bounds bounds, bool maximum)
    {
        ValidateBounds(bounds, "Static-model bounds");
        float direction = maximum ? 1.0f : -1.0f;
        return new Vec3
        {
            X = RequireFinite(bounds.MidPoint.X + direction * bounds.HalfSize.X, "Bounds X"),
            Y = RequireFinite(bounds.MidPoint.Y + direction * bounds.HalfSize.Y, "Bounds Y"),
            Z = RequireFinite(bounds.MidPoint.Z + direction * bounds.HalfSize.Z, "Bounds Z")
        };
    }

    private static void ValidateBounds(Bounds bounds, string description)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        RequireFinite(bounds.MidPoint, description + " midpoint");
        RequireFinite(bounds.HalfSize, description + " half-size");
        if (bounds.HalfSize.X < 0.0f ||
            bounds.HalfSize.Y < 0.0f ||
            bounds.HalfSize.Z < 0.0f)
        {
            throw new InvalidDataException($"The {description} has a negative half-size.");
        }
    }

    private static void RequireFinite(Vec3 value, string description)
    {
        RequireFinite(value.X, description + " X");
        RequireFinite(value.Y, description + " Y");
        RequireFinite(value.Z, description + " Z");
    }

    private static float RequireFinite(float value, string description)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException($"The {description} is non-finite.");
        return value;
    }

    private static MaterialAsset CreateMaterialReference(string? name, int index)
    {
        if (string.IsNullOrEmpty(name) || name[0] == ',' || name.Contains('\0'))
        {
            throw new InvalidDataException(
                $"Collision material row {index} has invalid asset name '{name}'.");
        }
        string renderName = name switch
        {
            // IW4 world geometry uses the 3D default material; the bare
            // $default asset is the 2D engine/UI fallback.
            "$default" or "$default3d" => "w/$default3d",
            _ when name[0] == '$' || name.StartsWith("w/", StringComparison.Ordinal) ||
                   name.StartsWith("wc/", StringComparison.Ordinal) ||
                   name.StartsWith("m/", StringComparison.Ordinal) ||
                   name.Contains("/w/", StringComparison.Ordinal) ||
                   name.Contains("/wc/", StringComparison.Ordinal) ||
                   name.Contains("/m/", StringComparison.Ordinal) => name,
            _ => "w/" + name
        };
        return new MaterialAsset
        {
            Info = new MaterialInfo { Name = "," + renderName }
        };
    }

    private static void ValidateAssetName(string assetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);
        if (!D3dbspAssetTypeFacts.IsOwnedD3dbspName(assetName))
        {
            throw new ArgumentException(
                "The map asset name must be an owned .d3dbsp wire name without a comma prefix.",
                nameof(assetName));
        }
    }

    private static void ValidateSuppliedLighting(D3dbspLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Lightmaps);
        ArgumentNullException.ThrowIfNull(request.OutdoorLookupMatrix);
        if (request.UseCompiledLighting && (request.ForceFullbright || request.Lightmaps.Count != 0))
            throw new ArgumentException("Compiled lighting cannot be combined with forced fullbright or supplied lightmaps.", nameof(request));
        if (request.Lightmaps.Count > D3dbspGfxCodec.NoLightmapIndex)
        {
            throw new ArgumentException(
                $"Supplied lighting supports at most {D3dbspGfxCodec.NoLightmapIndex} lightmap arrays.", nameof(request));
        }
        if (request.ForceFullbright &&
            (request.Lightmaps.Count != 0 || request.OutdoorImage is not null ||
                request.OutdoorLookupMatrix.Count != 0))
        {
            throw new ArgumentException("Forced fullbright cannot be combined with supplied lighting.", nameof(request));
        }
        if ((request.OutdoorImage is null) != (request.OutdoorLookupMatrix.Count == 0))
            throw new ArgumentException("An outdoor image and its lookup matrix must be supplied together.", nameof(request));
        if (request.OutdoorImage is not null &&
            (request.OutdoorLookupMatrix.Count != 16 || request.OutdoorLookupMatrix.Any(value => !float.IsFinite(value))))
        {
            throw new ArgumentException("The outdoor lookup matrix requires 16 finite values.", nameof(request));
        }

        var imageKeys = new HashSet<AssetKey>();
        for (int index = 0; index < request.Lightmaps.Count; index++)
        {
            GfxLightmapArray lightmap = request.Lightmaps[index] ??
                throw new InvalidDataException($"Supplied lightmap {index} is null.");
            GfxImageAsset primary = lightmap.Primary ??
                throw new InvalidDataException($"Supplied lightmap {index} has no primary image.");
            GfxImageAsset secondary = lightmap.Secondary ??
                throw new InvalidDataException($"Supplied lightmap {index} has no secondary image.");
            ValidateSuppliedLightingImage(primary, GfxImageBaseFormat.B8, ImageCategory.Lightmap, imageKeys);
            ValidateSuppliedLightingImage(secondary, GfxImageBaseFormat.A8R8G8B8, ImageCategory.Lightmap, imageKeys);
            if (primary.Width != secondary.Width * 2 || primary.Height != secondary.Height)
            {
                throw new InvalidDataException(
                    $"Supplied lightmap {index} primary and secondary images require a 2:1 width ratio and equal heights.");
            }
        }
        if (request.OutdoorImage is { } outdoor)
            ValidateSuppliedLightingImage(outdoor, GfxImageBaseFormat.B8, ImageCategory.AutoGenerated, imageKeys);
    }

    private static void ValidateSuppliedLightingImage(
        GfxImageAsset image,
        GfxImageBaseFormat format,
        ImageCategory category,
        HashSet<AssetKey> imageKeys)
    {
        if (string.IsNullOrWhiteSpace(image.Name) || image.Name.StartsWith(','))
            throw new InvalidDataException("Supplied lighting requires named, owned image definitions.");
        if (!imageKeys.Add(AssetKey.FromDefinition(image)))
            throw new InvalidDataException($"Supplied lighting uses image '{image.Name}' more than once.");
        if (image.FormatEncoding.BaseFormat != format || image.FormatEncoding.Flags != GfxImageFormatFlags.None ||
            image.MapType != MapType.TwoDimensional || image.DimensionCount != GfxImageDimension.TwoDimensional ||
            image.IsCubemap || image.Width == 0 || image.Height == 0 || image.Depth != 1 ||
            image.LevelCount != 1 || image.BaseLevelCount != 1 ||
            image.BaseWidth != image.Width || image.BaseHeight != image.Height || image.BaseDepth != 1 ||
            image.TextureSemantic != TextureSemantic.Function || image.Category != category || image.UsesSrgbReads ||
            image.StreamData.Any(part => part.HasStreamingData))
        {
            throw new InvalidDataException(
                $"Supplied lighting image '{image.Name}' requires a resident, single-level native {format} Function/{category} profile.");
        }
        int byteCount = GfxImagePixelLayout.ComputePayloadByteCount(
            image.FormatEncoding, image.LevelCount, image.IsCubemap, image.TextureRemap,
            image.Width, image.Height, image.Depth);
        if (byteCount <= 0 || image.PayloadByteCount != byteCount || image.PayloadBytes.Count != byteCount)
        {
            throw new InvalidDataException(
                $"Supplied lighting image '{image.Name}' does not contain its complete {byteCount}-byte native payload.");
        }
    }

    private static int ValidateSourceProfile(
        D3dbspFile file,
        bool forceFullbright)
    {
        if (!file.HasLump(D3dbspLumpType.RenderSpatial) &&
            file.GetRequiredData(D3dbspLumpType.Cells).Length != 112)
        {
            throw new NotSupportedException(
                "Strict fastfile conversion currently requires exactly one compiled render cell.");
        }
        foreach (D3dbspLumpType type in new[]
                 {
                     D3dbspLumpType.CullGroups,
                     D3dbspLumpType.CullGroupIndices,
                     D3dbspLumpType.PortalVerts,
                     D3dbspLumpType.Portals,
                     D3dbspLumpType.PathConnections,
                     D3dbspLumpType.UnlayeredCullGroups
                 })
        {
            if (!file.GetOptionalData(type).IsEmpty)
            {
                throw new NotSupportedException(
                    $"Strict fastfile conversion does not yet support nonempty {type} data.");
            }
        }

        int lightByteCount = file.GetOptionalData(D3dbspLumpType.LightBytes).Length;
        if (lightByteCount != 0 && lightByteCount % (3 * 1024 * 1024) != 0)
        {
            throw new InvalidDataException(
                $"The LightBytes lump has noncanonical length {lightByteCount}.");
        }

        return forceFullbright ? lightByteCount : 0;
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

    private static uint CalculateChecksum(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1024 * 1024,
            FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        uint crc = uint.MaxValue;
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            for (int index = 0; index < count; index++)
            {
                crc ^= buffer[index];
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
            }
        }
        return ~crc;
    }
}
