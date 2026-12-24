using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Assets.XModel;
using IW4.Runtime.Assets.Images;
using IW4.Render.Assets;
using IW4.Render.Geometry;
using IW4.Render.Geometry.Shadows;
using IW4.Render.Geometry.XModel;
using IW4.Render.Materials;
using IW4.Render.SceneBuilding.Batching;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Textures;

namespace IW4.Render.SceneBuilding;

public sealed partial class MapSceneBuilder
{
    private static IReadOnlyList<MapRenderWorldSunShadowCasterBatch>
        BuildWorldSunShadowCasterBatches(
            GfxWorldAsset world,
            IReadOnlyList<PreparedWorldSurfaceGeometry> preparedSurfaces,
            int staticSurfaceCount,
            IReadOnlyList<WorldSurfacePlacement?> placements,
            PreparedDynamicEntities? dynamicEntities,
            List<MapRenderDynamicShadowBatch> dynamicCasters,
            RenderAssetLookup lookup,
            IGfxImagePayloadResolver imageStreams,
            RenderTextureCache textureCache,
            HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
            ref int decodedTextureCount,
            ref int skippedTextureCount,
            out IReadOnlyList<
                MapRenderSunShadowWorldCasterRejection> rejections)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(preparedSurfaces);
        ArgumentNullException.ThrowIfNull(lookup);
        if (preparedSurfaces.Count != world.Dpvs.Surfaces.Count)
        {
            throw new ArgumentException(
                "Prepared world geometry must remain index-parallel with GfxWorld.dpvs.surfaces.",
                nameof(preparedSurfaces));
        }
        if (staticSurfaceCount < 0 ||
            staticSurfaceCount > world.Dpvs.Surfaces.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(staticSurfaceCount));
        }

        var result = new List<MapRenderWorldSunShadowCasterBatch>();
        var rejected = new List<
            MapRenderSunShadowWorldCasterRejection>();
        for (int surfaceIndex = 0;
             surfaceIndex < placements.Count;
             surfaceIndex++)
        {
            List<int>? brushOwners = null;
            if (surfaceIndex >= staticSurfaceCount &&
                (dynamicEntities is null || placements[surfaceIndex] is not { } placement ||
                 !dynamicEntities.Brushes.TryGetValue(placement.BrushModelIndex, out brushOwners)))
                continue;

            GfxSurface surface = world.Dpvs.Surfaces[surfaceIndex];
            MaterialAsset? material = surface.Material ??
                lookup.ResolveMaterial(surface.MaterialPointer);
            if (material is null)
            {
                rejected.Add(new(
                    surfaceIndex,
                    MapRenderSunShadowWorldCasterRejectionKind
                        .MaterialUnavailable,
                    MaterialFailure: null,
                    "The canonical world material is unavailable."));
                continue;
            }

            MapRenderSunShadowCasterMaterialPlanResult planResult =
                MapRenderSunShadowCasterMaterialPlanner.Plan(
                    material,
                    lookup);
            if (planResult.Plan is not { } plan)
            {
                MaterialTechniqueSetAsset? techniqueSet =
                    material.TechniqueSet ??
                    lookup.ResolveTechniqueSet(
                        material.TechniqueSetPointer);
                bool nativeNullSlot =
                    planResult.Failure?.Kind ==
                        MapRenderSunShadowCasterMaterialFailureKind
                            .Slot2TechniqueUnavailable &&
                    techniqueSet is not null &&
                    MapRenderSunShadowCasterMaterialPlanner
                        .IsNativeNullSlot2Rejection(techniqueSet);
                rejected.Add(new(
                    surfaceIndex,
                    nativeNullSlot
                        ? MapRenderSunShadowWorldCasterRejectionKind
                            .NativeNullTechniqueSlot
                        : MapRenderSunShadowWorldCasterRejectionKind
                            .MaterialContractUnavailable,
                    planResult.Failure,
                    nativeNullSlot
                        ? "Native slot-2 selector rejected a literal null technique cell before draw setup."
                        : planResult.Failure?.Detail ??
                            "The exact slot-2 material contract is unavailable."));
                continue;
            }
            if (!TryPrepareSunShadowCasterPayload(
                    world,
                    surface,
                    preparedSurfaces[surfaceIndex],
                    plan,
                    imageStreams,
                    textureCache,
                    failedTextureCacheKeys,
                    ref decodedTextureCount,
                    ref skippedTextureCount,
                    out MapRenderSunShadowCasterGeometry? geometry,
                    out UvRoute? cutoutUvRoute,
                    out Texture? cutoutTexture) || geometry is null)
            {
                rejected.Add(new(
                    surfaceIndex,
                    MapRenderSunShadowWorldCasterRejectionKind
                        .PayloadUnavailable,
                    MaterialFailure: null,
                    "The exact slot-2 geometry, UV route, or texture payload could not be prepared."));
                continue;
            }

            if (brushOwners is not null)
            {
                dynamicCasters.Add(new MapRenderDynamicShadowBatch(plan, geometry, cutoutTexture, 0,
                    brushOwners.ToArray()));
                continue;
            }

            result.Add(new MapRenderWorldSunShadowCasterBatch(
                surfaceIndex,
                surface,
                plan,
                geometry,
                cutoutUvRoute,
                cutoutTexture));
        }

        rejections = Array.AsReadOnly(rejected.ToArray());
        return Array.AsReadOnly(result.ToArray());
    }

    private static IEnumerable<ModelShadowCasterBatchBuilder>
        BuildModelShadowCasterBatches(
            IReadOnlyList<PreparedModelSource?> sources,
            RenderAssetLookup lookup,
            IGfxImagePayloadResolver imageStreams,
            RenderTextureCache textureCache,
            HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
            ref int decodedTextureCount,
            ref int skippedTextureCount,
            out IReadOnlyList<MapRenderSunShadowStaticCasterExpectation> expectations,
            HashSet<(int Object, int Lod, int Surface)>? dynamicSurfaces = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(lookup);

        var materialPlans = new Dictionary<MaterialAsset,
            MapRenderSunShadowCasterMaterialPlan?>(
                ReferenceEqualityComparer.Instance);
        var builders = new Dictionary<
            (XModelAsset Model, int Lod, int Surface),
            ModelShadowCasterBatchBuilder>();
        var expectationRows = new List<
            MapRenderSunShadowStaticCasterExpectation>();
        MapRenderSunShadowCasterMaterialPlan? sharedModelCasterPlan = dynamicSurfaces is null
            ? MapRenderSunShadowCasterMaterialPlanner.PlanFixedStaticModelCaster(lookup).Plan
            : null;

        for (int drawInstIndex = 0; drawInstIndex < sources.Count; drawInstIndex++)
        {
            if (sources[drawInstIndex] is not { } source)
                continue;

            XModelAsset model = source.Model;
            foreach (XModelLodGeometry lodGeometry in source.LodGeometries)
            {
                for (int surfaceOffset = 0;
                     surfaceOffset < lodGeometry.SurfaceCount;
                     surfaceOffset++)
                {
                    int materialSurfaceIndex = checked(
                        lodGeometry.MaterialSurfaceStart + surfaceOffset);
                    if (dynamicSurfaces is not null &&
                        !dynamicSurfaces.Contains((drawInstIndex, lodGeometry.LodIndex, materialSurfaceIndex)))
                        continue;

                    MaterialAsset? material =
                        SelectStaticModelSurfaceMaterial(
                            model,
                            materialSurfaceIndex);
                    if (material is null)
                        continue;

                    // Static instances route by gameFlags. FUN_00372B78 instead
                    // checks the selected dynamic surface's own slot 2.
                    MapRenderSunShadowStaticMaterialEligibility eligibility = default;
                    if (source.StaticDraw is { } draw)
                    {
                        eligibility = MapRenderSunShadowStaticMaterialEligibilityClassifier.Classify(material);
                        if (!eligibility.IsEligible)
                            continue;

                        expectationRows.Add(new MapRenderSunShadowStaticCasterExpectation(
                            drawInstIndex, lodGeometry.LodIndex, materialSurfaceIndex,
                            source.Placement.Origin, draw.Placement.Scale, draw.CullDist, eligibility));
                    }

                    MapRenderSunShadowCasterMaterialPlan? plan;
                    // Bit 0x40 has priority and selects the shared
                    // m/shadowcaster sorted-index key. The phase root sets
                    // baseTechType 2 and the generic backend executes
                    // build_shadowmap_model_nc.
                    if ((eligibility.RouteBits &
                            MaterialGameFlags.CastsShadow) != 0)
                    {
                        plan = sharedModelCasterPlan;
                    }
                    else if (!materialPlans.TryGetValue(
                                 material,
                                 out plan))
                    {
                        plan = MapRenderSunShadowCasterMaterialPlanner.Plan(
                            material,
                            lookup).Plan;
                        materialPlans.Add(material, plan);
                    }
                    if (plan is null)
                        continue;

                    XSurface surface =
                        lodGeometry.ModelSurfs.Surfaces[surfaceOffset];
                    var key = (model, lodGeometry.LodIndex, surfaceOffset);
                    if (!builders.TryGetValue(
                            key,
                            out ModelShadowCasterBatchBuilder? builder))
                    {
                        if (!TryPrepareModelShadowCasterPayload(
                                surface,
                                plan,
                                imageStreams,
                                textureCache,
                                failedTextureCacheKeys,
                                ref decodedTextureCount,
                                ref skippedTextureCount,
                                out MapRenderSunShadowCasterGeometry? geometry,
                                out UvRoute? cutoutUvRoute,
                                out Texture? cutoutTexture) || geometry is null)
                        {
                            continue;
                        }

                        builder = new ModelShadowCasterBatchBuilder(
                            model, lodGeometry, surfaceOffset, eligibility, plan, geometry, cutoutUvRoute, cutoutTexture);
                        builders.Add(key, builder);
                    }
                    builder.Add(source, drawInstIndex, material);
                }
            }
        }

        expectations = Array.AsReadOnly(expectationRows.ToArray());
        return builders.Values;
    }

    private static bool TryPrepareSunShadowCasterPayload(
        GfxWorldAsset world,
        GfxSurface surface,
        PreparedWorldSurfaceGeometry preparedGeometry,
        MapRenderSunShadowCasterMaterialPlan plan,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount,
        out MapRenderSunShadowCasterGeometry? geometry,
        out UvRoute? cutoutUvRoute,
        out Texture? cutoutTexture)
    {
        bool cutout = plan is MapRenderSunShadowCutoutCasterMaterialPlan;
        bool usesVertexColor = plan is
            MapRenderSunShadowCutoutCasterMaterialPlan
            {
                UsesVertexColor: true
            };
        WorldVertexDecoder? uvDecoder = null;
        cutoutUvRoute = null;
        cutoutTexture = null;
        if (cutout)
        {
            int backendRow = WorldVertexLayout.ResolveEffectiveBackendRow(
                plan.Technique.Flags,
                plan.TechniqueSet.WorldVertexFormat);
            var layout = new WorldVertexLayoutSelection(
                plan.TechniqueSet.WorldVertexFormat,
                backendRow,
                $"sun-shadow slot-2 row {backendRow}");
            uvDecoder = SelectWorldVertexDecoder(
                world,
                layout,
                MapRenderSunShadowCasterMaterialPlanner
                    .CutoutEngineRouteSource,
                texCoordSourceIsEngineRouted: true,
                out UvRoute resolvedRoute);
            if (uvDecoder is null || !uvDecoder.HasTexCoord)
            {
                geometry = null;
                return false;
            }
            cutoutUvRoute = resolvedRoute;

            var cutoutPlan = (MapRenderSunShadowCutoutCasterMaterialPlan)plan;
            if (!TryDecodeTexture(
                    cutoutPlan.Sampler.Image,
                    cutoutPlan.Sampler.Texture.SamplerState,
                    imageStreams,
                    textureCache,
                    failedTextureCacheKeys,
                    includeAuthoredMipChain: true,
                    ref decodedTextureCount,
                    ref skippedTextureCount,
                    out cutoutTexture) ||
                cutoutTexture is null)
            {
                geometry = null;
                cutoutUvRoute = null;
                return false;
            }
        }

        return TryBuildWorldSunShadowCasterGeometry(
            surface,
            preparedGeometry,
            uvDecoder,
            cutout,
            usesVertexColor,
            out geometry);
    }

    private static bool TryPrepareModelShadowCasterPayload(
        XSurface surface,
        MapRenderSunShadowCasterMaterialPlan plan,
        IGfxImagePayloadResolver imageStreams,
        RenderTextureCache textureCache,
        HashSet<RenderTextureCacheKey> failedTextureCacheKeys,
        ref int decodedTextureCount,
        ref int skippedTextureCount,
        out MapRenderSunShadowCasterGeometry? geometry,
        out UvRoute? cutoutUvRoute,
        out Texture? cutoutTexture)
    {
        bool cutout = plan is MapRenderSunShadowCutoutCasterMaterialPlan;
        bool usesVertexColor = plan is
            MapRenderSunShadowCutoutCasterMaterialPlan
            {
                UsesVertexColor: true
            };
        XSurfaceVertexDecoder? uvDecoder = null;
        cutoutUvRoute = null;
        cutoutTexture = null;
        if (cutout)
        {
            uvDecoder = SelectStaticVertexDecoder(
                MapRenderSunShadowCasterMaterialPlanner
                    .CutoutEngineRouteSource);
            if (uvDecoder is null)
            {
                geometry = null;
                return false;
            }
            cutoutUvRoute = BuildStaticModelUvRoute(
                MapRenderSunShadowCasterMaterialPlanner
                    .CutoutEngineRouteSource);

            var cutoutPlan = (MapRenderSunShadowCutoutCasterMaterialPlan)plan;
            if (!TryDecodeTexture(
                    cutoutPlan.Sampler.Image,
                    cutoutPlan.Sampler.Texture.SamplerState,
                    imageStreams,
                    textureCache,
                    failedTextureCacheKeys,
                    includeAuthoredMipChain: true,
                    ref decodedTextureCount,
                    ref skippedTextureCount,
                    out cutoutTexture) ||
                cutoutTexture is null)
            {
                geometry = null;
                cutoutUvRoute = null;
                return false;
            }
        }

        return TryBuildStaticSunShadowCasterGeometry(
            surface,
            uvDecoder,
            cutout,
            usesVertexColor,
            out geometry);
    }

    internal static bool TryBuildWorldSunShadowCasterGeometry(
        GfxSurface surface,
        PreparedWorldSurfaceGeometry preparedGeometry,
        WorldVertexDecoder? cutoutUvDecoder,
        bool cutout,
        bool usesVertexColor,
        out MapRenderSunShadowCasterGeometry? geometry)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(preparedGeometry);
        geometry = null;
        if (!preparedGeometry.Matches(surface) ||
            (cutout && cutoutUvDecoder is null) ||
            (usesVertexColor && !cutout))
        {
            return false;
        }

        int stride = cutout
            ? MapRenderSunShadowCasterGeometry.CutoutVertexFloatCount
            : MapRenderSunShadowCasterGeometry.OpaqueVertexFloatCount;
        var vertices = new List<float>(
            checked(preparedGeometry.SourceVertexCount * stride));
        var indices = new List<uint>(
            checked(preparedGeometry.SolidTriangleCount * 3));
        var destinationBySourceSlot = new int[
            preparedGeometry.SourceVertexCount];
        Array.Fill(destinationBySourceSlot, -1);

        foreach (PreparedWorldSurfaceTriangle triangle in
                 preparedGeometry.Triangles)
        {
            if (!TryAdd(triangle.VertexSlot0, out uint index0) ||
                !TryAdd(triangle.VertexSlot1, out uint index1) ||
                !TryAdd(triangle.VertexSlot2, out uint index2))
            {
                return false;
            }
            indices.Add(index0);
            indices.Add(index1);
            indices.Add(index2);
        }
        if (indices.Count == 0)
            return false;

        geometry = new MapRenderSunShadowCasterGeometry(
            cutout,
            usesVertexColor,
            vertices,
            indices);
        return true;

        bool TryAdd(int sourceSlot, out uint destinationIndex)
        {
            int existing = destinationBySourceSlot[sourceSlot];
            if (existing >= 0)
            {
                destinationIndex = checked((uint)existing);
                return true;
            }
            if (!preparedGeometry.TryGetPosition(
                    sourceSlot,
                    out Vector3 position))
            {
                destinationIndex = 0;
                return false;
            }

            Vector2 uv = default;
            Vector4 vertexColor = Vector4.One;
            if (cutout &&
                !cutoutUvDecoder!.TryReadTexCoord(
                    surface,
                    preparedGeometry.GetSourceVertexIndex(sourceSlot),
                    out uv))
            {
                destinationIndex = 0;
                return false;
            }
            if (usesVertexColor &&
                !cutoutUvDecoder!.TryReadBlendWeights(
                    surface,
                    preparedGeometry.GetSourceVertexIndex(sourceSlot),
                    out vertexColor))
            {
                destinationIndex = 0;
                return false;
            }
            if (!IsReasonable(uv))
            {
                destinationIndex = 0;
                return false;
            }

            destinationIndex = checked((uint)(vertices.Count / stride));
            destinationBySourceSlot[sourceSlot] =
                checked((int)destinationIndex);
            AddSunShadowVertex(vertices, position, vertexColor, uv, cutout);
            return true;
        }
    }

    internal static bool TryBuildStaticSunShadowCasterGeometry(
        XSurface surface,
        XSurfaceVertexDecoder? cutoutUvDecoder,
        bool cutout,
        bool usesVertexColor,
        out MapRenderSunShadowCasterGeometry? geometry)
    {
        ArgumentNullException.ThrowIfNull(surface);
        geometry = null;
        if (surface.VertCount <= 0 ||
            surface.TriCount <= 0 ||
            (cutout && cutoutUvDecoder is null) ||
            (usesVertexColor && !cutout))
        {
            return false;
        }

        int stride = cutout
            ? MapRenderSunShadowCasterGeometry.CutoutVertexFloatCount
            : MapRenderSunShadowCasterGeometry.OpaqueVertexFloatCount;
        var vertices = new List<float>(checked(surface.VertCount * stride));
        var indices = new List<uint>(checked(surface.TriCount * 3));
        var destinationBySourceIndex = new int[surface.VertCount];
        Array.Fill(destinationBySourceIndex, -1);

        for (int triangleIndex = 0;
             triangleIndex < surface.TriCount;
             triangleIndex++)
        {
            int sourceOffset = checked(triangleIndex * 3);
            if (sourceOffset + 2 >= surface.TriIndices.Count ||
                !TryAdd(surface.TriIndices[sourceOffset], out uint index0) ||
                !TryAdd(surface.TriIndices[sourceOffset + 1], out uint index1) ||
                !TryAdd(surface.TriIndices[sourceOffset + 2], out uint index2))
            {
                return false;
            }
            indices.Add(index0);
            indices.Add(index1);
            indices.Add(index2);
        }
        if (indices.Count == 0)
            return false;

        geometry = new MapRenderSunShadowCasterGeometry(
            cutout,
            usesVertexColor,
            vertices,
            indices);
        return true;

        bool TryAdd(int sourceIndex, out uint destinationIndex)
        {
            if ((uint)sourceIndex >= (uint)surface.VertCount)
            {
                destinationIndex = 0;
                return false;
            }
            int existing = destinationBySourceIndex[sourceIndex];
            if (existing >= 0)
            {
                destinationIndex = checked((uint)existing);
                return true;
            }
            if (!XSurfaceVertexDecoder.TryReadPosition(
                    surface,
                    sourceIndex,
                    out Vector3 position))
            {
                destinationIndex = 0;
                return false;
            }

            Vector2 uv = default;
            Vector4 vertexColor = Vector4.One;
            if (cutout &&
                !cutoutUvDecoder!.TryReadTexCoord(
                    surface,
                    sourceIndex,
                    out uv))
            {
                destinationIndex = 0;
                return false;
            }
            if (usesVertexColor &&
                !cutoutUvDecoder!.TryReadColor(
                    surface,
                    sourceIndex,
                    out vertexColor))
            {
                destinationIndex = 0;
                return false;
            }
            if (!IsReasonable(uv))
            {
                destinationIndex = 0;
                return false;
            }

            destinationIndex = checked((uint)(vertices.Count / stride));
            destinationBySourceIndex[sourceIndex] =
                checked((int)destinationIndex);
            AddSunShadowVertex(vertices, position, vertexColor, uv, cutout);
            return true;
        }
    }

    private static void AddSunShadowVertex(List<float> vertices, Vector3 position,
        Vector4 vertexColor, Vector2 uv, bool cutout)
    {
        vertices.Add(position.X);
        vertices.Add(position.Y);
        vertices.Add(position.Z);
        if (!cutout)
            return;

        vertices.Add(vertexColor.X);
        vertices.Add(vertexColor.Y);
        vertices.Add(vertexColor.Z);
        vertices.Add(vertexColor.W);
        vertices.Add(uv.X);
        vertices.Add(uv.Y);
    }

    private static bool IsReasonable(Vector2 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        MathF.Abs(value.X) <= MaxReasonableTexCoord &&
        MathF.Abs(value.Y) <= MaxReasonableTexCoord;
}
