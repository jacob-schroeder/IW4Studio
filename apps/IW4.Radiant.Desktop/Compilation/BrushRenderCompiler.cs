using IW4.Game.Codecs.GfxMap;
using System.Numerics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Game.Math;
using IW4.Radiant.Desktop.Compilation.Lighting;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Editing;
using IW4.Render.WebGpu;
using IW4.Radiant.Desktop.Rendering;
using Bounds = IW4.Game.Math.Bounds;

namespace IW4.Radiant.Desktop.Compilation;

internal static class BrushRenderCompiler
{
    internal static ComWorldAsset CompilePrimaryLights(MapDocument document, string assetName, MapStageLighting stages)
    {
        var lights = new List<ComPrimaryLight>
        {
            new() { Type = GfxLightType.None }
        };
        for (byte index = 1; index <= stages.SunCount; index++)
        {
            MapSunProperties sun = stages.Sun(index);
            Vector3 color = sun.Color * sun.Intensity;
            if (!BrushGeometry.IsFinite(color))
                throw new InvalidDataException("The authored sun color and intensity exceed the supported numeric range.");
            lights.Add(new ComPrimaryLight
            {
                Type = GfxLightType.Directional, Color = ToVec3(color), Dir = ToVec3(sun.Direction)
            });
        }
        foreach (var (_, light, _) in MapLight.EnumeratePrimary(document, stages.SunCount))
        {
            // Omni diffuse stays spherical. Its native shadow pass uses these stock
            // 120-degree outer / 90-degree inner cones with a fixed downward projection.
            float outer = light.IsSpotlight ? MathF.Cos(light.OuterAngle) : 0.49999997f;
            lights.Add(new ComPrimaryLight
            {
                Type = light.IsSpotlight ? GfxLightType.Spot : GfxLightType.Omni,
                Color = ToVec3(light.Color), Origin = ToVec3(light.Origin), Radius = light.Radius,
                // Native Spot direction points toward the source, opposite its aim target.
                Dir = ToVec3(light.IsSpotlight ? -light.Direction : Vector3.UnitZ),
                // PS3 selects eligible lights within its runtime shadow budget.
                CanUseShadowMapRaw = light.DynamicShadows ? (byte)1 : (byte)0,
                Exponent = light.IsSpotlight ? checked((byte)light.Exponent) : (byte)0,
                CosHalfFovOuter = outer,
                CosHalfFovInner = light.IsSpotlight ? MathF.Cos(light.InnerAngle) : 0.70710677f,
                CosHalfFovExpanded = light.IsMoving ? MathF.Cos(light.CoverageAngle) : outer,
                RotationLimit = light.IsMoving ? MathF.Cos(light.SweepAngle * (MathF.PI / 360)) : 1,
                DefName = MapLightDefaults.Definition
            });
        }
        return new ComWorldAsset
        {
            Name = assetName,
            IsInUse = 1,
            PrimaryLightCount = lights.Count,
            PrimaryLights = lights
        };
    }

    internal static GfxWorldAsset Compile(
        MapDocument document, string assetName, ClipMapAsset clip, ComWorldAsset com,
        IReadOnlyDictionary<string, MaterialSource> materialSources, IReadOnlyDictionary<string, XModelSource> models,
        IReadOnlyList<Vector3> probeOrigins, MapStageLighting stages,
        IReadOnlyList<MapPolygon> portalOpenings, IReadOnlyList<MapBrush> lightGridVolumes,
        MapBuildSettings settings, CancellationToken cancellationToken, IProgress<string>? progress = null)
    {
        progress?.Report("Compiling render surfaces…");
        MapRenderSurface[] polygons = MapSurfaceCompiler.Compile(document, materialSources, stages, settings);
        Matrix4x4[] modelTransforms = [Matrix4x4.Identity, .. MapCompiler.BrushEntities(document).Select(entity =>
            Matrix4x4.CreateTranslation(-EditorSession.EntityOrigin(entity)) * Matrix4x4.Transpose(EntityOrientation.Rotation(entity)))];
        if (polygons.Length == 0)
            throw new InvalidDataException("Compilation requires at least one renderable brush face or mesh triangle.");
        progress?.Report("Preparing lighting and shadow geometry…");
        var lightingScene = new BrushLightingScene(document, polygons, materialSources, models, stages, cancellationToken, settings);
        using WebGpuRayTraversal? traversal = lightingScene.CreateGpuTraversal();
        progress?.Report($"Lighting acceleration: {(traversal is null ? "CPU" : "WebGPU compute")}.");
        var (lightmaps, faceUvs, faceLightmapIndices) = BrushLightmapCompiler.BakeLightmaps(lightingScene, traversal, progress);
        GfxLightGrid lightGrid = BrushLightGridCompiler.BakeLightGrid(lightingScene, traversal, lightGridVolumes, progress);
        var (probeImages, probes) = BrushReflectionCompiler.CaptureProbes(lightingScene, probeOrigins, traversal, progress);
        progress?.Report("Assembling rendered geometry…");
        int vertexCount = polygons.Sum(polygon => polygon.Vertices.Length);
        var positions = new byte[checked(vertexCount * WorldVertexCodec.PositionStride)];
        var layers = new byte[checked(vertexCount * WorldVertexCodec.LayerStride)];
        var indices = new List<ushort>();
        var surfaces = new GfxSurface[polygons.Length];
        var surfaceBounds = new GfxSurfaceBounds[polygons.Length];
        var materials = new Dictionary<string, MaterialAsset>(StringComparer.Ordinal);
        foreach (var collisionMaterial in clip.Materials)
        {
            string name = collisionMaterial.Name ?? throw new InvalidDataException("A collision material has no name.");
            // Collision rows repeat a material name for each authored brush contents category.
            if (ClipBrushMaterial.IsCollisionOnly(name) || CaulkMaterial.IsCaulk(name) ||
                name == MapCompiler.TriggerMaterial || materials.ContainsKey(name)) continue;
            materials.Add(name, new MaterialAsset
            {
                Info = new MaterialInfo
                {
                    Name = name,
                    GameFlags = materialSources[name].GameFlags,
                    SortKey = (MaterialSortKey)materialSources[name].Surface.SortKey,
                    SurfaceTypeBits = materialSources[name].SurfaceTypeBits
                }
            });
        }
        int firstVertex = 0;
        for (int faceIndex = 0; faceIndex < polygons.Length; faceIndex++)
        {
            MapRenderSurface polygon = polygons[faceIndex];
            Matrix4x4 local = modelTransforms[polygon.ModelIndex];
            cancellationToken.ThrowIfCancellationRequested();
            bool isSky = materialSources[polygon.Material].IsSky;
            if (!materials.TryGetValue(polygon.Material, out MaterialAsset? material))
                throw new InvalidDataException($"Brush material '{polygon.Material}' is absent from the material table.");
            int localVertexCount = polygon.Vertices.Length;
            if (localVertexCount < 3 || checked((localVertexCount - 2) * 3) > ushort.MaxValue)
                throw new InvalidDataException($"Brush face {faceIndex} exceeds the v22 surface index range.");
            for (int vertexIndex = 0; vertexIndex < localVertexCount; vertexIndex++)
            {
                Vector3 point = Vector3.Transform(polygon.Vertices[vertexIndex], local);
                Vector2 uv = polygon.TextureCoordinates[vertexIndex];
                Vector4 color = polygon.Colors[vertexIndex];
                int index = checked(firstVertex + vertexIndex);
                WorldVertexCodec.WriteVertex(
                    positions.AsSpan(index * WorldVertexCodec.PositionStride, WorldVertexCodec.PositionStride),
                    layers.AsSpan(index * WorldVertexCodec.LayerStride, WorldVertexCodec.LayerStride),
                    ToVec3(point), ToVec3(Vector3.TransformNormal(polygon.Normals[vertexIndex], local)),
                    ToVec3(Vector3.TransformNormal(polygon.Tangents[vertexIndex], local)), ToVec3(Vector3.TransformNormal(polygon.Binormals[vertexIndex], local)),
                    ColorByte(color.X), ColorByte(color.Y), ColorByte(color.Z), ColorByte(color.W), uv.X, uv.Y, faceUvs[faceIndex][vertexIndex].X, faceUvs[faceIndex][vertexIndex].Y);
            }
            int firstIndex = indices.Count;
            // Native PS3 world triangles wind clockwise relative to their outward normals.
            for (int corner = 1; corner < localVertexCount - 1; corner++)
            {
                indices.Add(0);
                indices.Add(checked((ushort)(corner + 1)));
                indices.Add(checked((ushort)corner));
            }
            surfaces[faceIndex] = new GfxSurface
            {
                Material = material,
                LightmapIndex = faceLightmapIndices[faceIndex],
                ReflectionProbeIndex = isSky ? (byte)0 : NearestProbe(polygon.ReflectionCenter ?? polygon.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex) / polygon.Vertices.Length, probes),
                PrimaryLightIndex = lightingScene.PrimaryLightForFace(faceIndex),
                Flags = lightingScene.CastsSunShadow(faceIndex) ? GfxSurfaceFlags.CastsSunShadow : 0,
                Triangles = new SrfTriangles
                {
                    BaseVertex = firstVertex,
                    VertexLayerData = checked(firstVertex * WorldVertexCodec.LayerStride),
                    VertexCount = checked((ushort)localVertexCount),
                    TriCount = checked((ushort)(localVertexCount - 2)),
                    BaseIndex = firstIndex
                }
            };
            surfaceBounds[faceIndex] = new GfxSurfaceBounds { Bounds = GetBounds(RenderBoundsVertices(polygon, local)) };
            firstVertex = checked(firstVertex + localVertexCount);
        }

        int unbatchedWorldSurfaces = polygons.Count(polygon => polygon.ModelIndex == 0);
        int[] surfaceModels = polygons.Select(polygon => polygon.ModelIndex).ToArray();
        Plane[] portalPlanes = portalOpenings.Select(opening => new Plane(opening.Face.Normal,
            -Vector3.Dot(opening.Face.Normal, opening.Vertices[0]))).Distinct().ToArray();
        MergeCompatibleDraws(polygons, vertexCount, portalPlanes, ref surfaces, ref surfaceBounds, ref indices, ref surfaceModels);
        if (surfaces.Length > ushort.MaxValue)
            throw new InvalidDataException("Compilation supports at most 65535 native render surfaces after compatible draws are merged.");
        var modelRanges = new (int Start, int Count)[clip.NumSubModels];
        for (int i = 0; i < surfaceModels.Length; i++)
        {
            ref var range = ref modelRanges[surfaceModels[i]];
            if (range.Count == 0) range.Start = i;
            range.Count++;
        }
        int worldSurfaceCount = modelRanges[0].Count;

        // The render world must enclose both the authored placements and
        // every stored surface (inline brush-model vertices are entity-local).
        IEnumerable<Vector3> worldVertices = document.Brushes.SelectMany(brush => brush.GetVertices())
            .Concat(document.Terrains.SelectMany(terrain => terrain.Vertices))
            .Concat(polygons.SelectMany(polygon => RenderBoundsVertices(polygon, modelTransforms[polygon.ModelIndex])));
        if (portalOpenings.Count > 0)
            worldVertices = worldVertices.Concat(portalOpenings.SelectMany(opening => opening.Vertices))
                .Concat(probeOrigins).Concat(PlacementBounds(document, models));
        Bounds bounds = GetBounds(worldVertices);
        ushort[] surfaceIndices = Enumerable.Range(0, worldSurfaceCount).Select(index => checked((ushort)index)).ToArray();
        uint surfaceCount = checked((uint)worldSurfaceCount);
        uint surfaceWords = checked(4 * ((surfaceCount + 127) >> 7));
        var shadowSurfaces = surfaceIndices.Where(index =>
            (surfaces[index].Flags & GfxSurfaceFlags.CastsSunShadow) != 0)
            .ToLookup(index => (int)surfaces[index].PrimaryLightIndex);
        byte[] cellProbes = Enumerable.Range(probes.Count > 1 ? 1 : 0, probes.Count > 1 ? probes.Count - 1 : 1)
            .Select(index => checked((byte)index)).ToArray();
        MapBrush[] structuralBrushes = portalOpenings.Count == 0 ? [] : document.World.Brushes.Where(brush =>
            BrushContents.Read(brush) == BrushKind.Structural && brush.Faces.All(face =>
                CaulkMaterial.IsCaulk(face.Material) ||
                materialSources.TryGetValue(face.Material, out var source) && !source.IsSky && !source.IsWater &&
                !MaterialSource.IsEditorOnlyMaterial(face.Material, source) && source.Surface.DepthWrite &&
                !source.Surface.IsBlended && source.Surface.AlphaTest is null)).ToArray();
        var partition = RenderCellCompiler.Compile(bounds, surfaceBounds, surfaceIndices, cellProbes,
            unbatchedWorldSurfaces, portalOpenings.Select(opening => opening.Vertices).ToArray(), structuralBrushes, cancellationToken);
        return new GfxWorldAsset
        {
            Name = assetName,
            BaseName = Path.GetFileNameWithoutExtension(assetName),
            PlaneCount = partition.Planes.Planes.Count,
            NodeCount = partition.Planes.Nodes.Count,
            SurfaceCount = surfaces.Length,
            SunPrimaryLightIndex = stages.SunCount,
            PrimaryLightCount = com.PrimaryLightCount,
            DpvsPlanes = partition.Planes,
            CellTreeCounts = partition.Trees.Select(tree => new GfxCellTreeCount((uint)tree.AabbTrees.Count)).ToArray(),
            CellTrees = partition.Trees,
            Cells = partition.Cells,
            WorldDraw = new GfxWorldDraw
            {
                ReflectionProbeCount = checked((uint)probes.Count),
                ReflectionProbeImages = probeImages,
                ReflectionProbeOrigins = probes,
                LightmapCount = lightmaps.Count,
                Lightmaps = lightmaps,
                VertexCount = checked((uint)vertexCount),
                VertexData = new GfxWorldVertexData { PackedVertices = positions },
                VertexLayerDataSize = checked((uint)layers.Length),
                VertexLayerData = new GfxWorldVertexLayerData { PackedLayerData = layers },
                IndexCount = indices.Count,
                Indices = indices
            },
            LightGrid = lightGrid,
            ModelCount = clip.NumSubModels,
            Models = Enumerable.Range(0, clip.NumSubModels).Select(index =>
            {
                CModel collision = clip.CModels[index];
                var range = modelRanges[index];
                Bounds modelBounds = index == 0 ? bounds : new Bounds { MidPoint = collision.Mins, HalfSize = collision.Maxs };
                return new GfxBrushModel
                {
                    BoundsMins = [modelBounds.MidPoint.X, modelBounds.MidPoint.Y, modelBounds.MidPoint.Z],
                    BoundsMaxs = [modelBounds.HalfSize.X, modelBounds.HalfSize.Y, modelBounds.HalfSize.Z],
                    WritableMins = [modelBounds.MidPoint.X, modelBounds.MidPoint.Y, modelBounds.MidPoint.Z],
                    WritableMaxs = [modelBounds.HalfSize.X, modelBounds.HalfSize.Y, modelBounds.HalfSize.Z],
                    Radius = collision.Radius,
                    StartSurfIndex = checked((ushort)range.Start),
                    SurfaceCount = checked((ushort)range.Count)
                };
            }).ToArray(),
            Mins = [bounds.MidPoint.X, bounds.MidPoint.Y, bounds.MidPoint.Z],
            Maxs = [bounds.HalfSize.X, bounds.HalfSize.Y, bounds.HalfSize.Z],
            Checksum = clip.Checksum,
            ShadowGeom = Enumerable.Range(0, checked((int)com.PrimaryLightCount)).Select(light =>
            {
                ushort[] owned = shadowSurfaces[light].ToArray();
                return new GfxShadowGeometry { SurfaceCount = checked((ushort)owned.Length), SortedSurfIndex = owned };
            }).ToArray(),
            // PS3 sphere/box selectors accept zero-hull rows after radius checks.
            // Keep an allocated row for every primary; do not emit guessed KDOP hulls.
            LightRegions = Enumerable.Range(0, checked((int)com.PrimaryLightCount)).Select(_ => new GfxLightRegion()).ToArray(),
            Dpvs = new GfxWorldDpvsStatic
            {
                StaticSurfaceCount = surfaceCount,
                LitSurfsEnd = surfaceCount,
                VisibilityCounts = [surfaceCount, surfaceCount, surfaceCount, surfaceCount, surfaceCount, surfaceCount, 0, surfaceWords],
                SortedSurfIndex = partition.SortedSurfaces,
                Surfaces = surfaces,
                SurfaceBounds = surfaceBounds
            }
        };
    }

    private static void MergeCompatibleDraws(MapRenderSurface[] polygons, int vertexCount, Plane[] portalPlanes,
        ref GfxSurface[] surfaces, ref GfxSurfaceBounds[] bounds, ref List<ushort> indices, ref int[] models)
    {
        var merged = new List<GfxSurface>();
        var mergedBounds = new List<GfxSurfaceBounds>();
        var mergedIndices = new List<ushort>(indices.Count);
        var mergedModels = new List<int>();
        for (int first = 0; first < surfaces.Length;)
        {
            GfxSurface original = surfaces[first];
            bool displaced = polygons[first].Displacement > 0;
            int end = first + 1, vertices = original.Triangles.VertexCount, triangles = original.Triangles.TriCount;
            // Each distinct vertex base consumes a group in the bounded PS3 camera
            // list. Batch adjacent opaque world faces after their lighting is baked.
            bool opaqueWorld = models[first] == 0 && original.Material?.Info.SortKey is
                MaterialSortKey.OpaqueAmbient or MaterialSortKey.Opaque;
            int vertexLimit = displaced ? ushort.MaxValue : SrfTriangles.SoftwareTriangleCullVertexLimit;
            Bounds initial = bounds[first].Bounds;
            Vector3 center = ToVector(initial.MidPoint), extent = ToVector(initial.HalfSize);
            Vector3 batchMin = center - extent, batchMax = center + extent;
            while ((displaced || opaqueWorld) && end < surfaces.Length &&
                   (polygons[end].Displacement > 0) == displaced &&
                   models[end] == models[first] && surfaces[end].Material == original.Material &&
                   surfaces[end].LightmapIndex == original.LightmapIndex && surfaces[end].ReflectionProbeIndex == original.ReflectionProbeIndex &&
                   surfaces[end].PrimaryLightIndex == original.PrimaryLightIndex && surfaces[end].Flags == original.Flags &&
                   surfaces[end].Triangles.BaseVertex == original.Triangles.BaseVertex + vertices &&
                   vertices + surfaces[end].Triangles.VertexCount <= vertexLimit &&
                   (triangles + surfaces[end].Triangles.TriCount) * 3 <= ushort.MaxValue)
            {
                if (portalPlanes.Length != 0 && models[first] == 0)
                {
                    Bounds next = bounds[end].Bounds;
                    Vector3 nextCenter = ToVector(next.MidPoint), nextExtent = ToVector(next.HalfSize);
                    Vector3 min = Vector3.Min(batchMin, nextCenter - nextExtent);
                    Vector3 max = Vector3.Max(batchMax, nextCenter + nextExtent);
                    if (!SharesPortalSides(portalPlanes, center, extent, nextCenter, nextExtent, min, max)) break;
                    batchMin = min;
                    batchMax = max;
                }
                vertices += surfaces[end].Triangles.VertexCount;
                triangles += surfaces[end++].Triangles.TriCount;
            }

            int baseVertex = original.Triangles.BaseVertex;
            if (displaced)
            {
                // A final draw split can be small. Its conservative vertex span
                // may include real, unreferenced neighboring rows. Both streams
                // and every index are rebased together; no fabricated geometry.
                vertices = Math.Max(vertices, SrfTriangles.SoftwareTriangleCullVertexLimit + 1);
                if (vertexCount < vertices)
                    throw new InvalidDataException("An ocean draw has insufficient mesh vertices for native GPU clipping.");
                baseVertex = Math.Min(baseVertex, vertexCount - vertices);
            }
            int baseIndex = mergedIndices.Count;
            Vector3 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
            for (int index = first; index < end; index++)
            {
                SrfTriangles source = surfaces[index].Triangles;
                for (int triangleIndex = 0; triangleIndex < source.TriCount * 3; triangleIndex++)
                    mergedIndices.Add(checked((ushort)(source.BaseVertex + indices[source.BaseIndex + triangleIndex] - baseVertex)));
                Bounds box = bounds[index].Bounds;
                Vector3 midpoint = new(box.MidPoint.X, box.MidPoint.Y, box.MidPoint.Z);
                Vector3 halfSize = new(box.HalfSize.X, box.HalfSize.Y, box.HalfSize.Z);
                minimum = Vector3.Min(minimum, midpoint - halfSize);
                maximum = Vector3.Max(maximum, midpoint + halfSize);
            }
            merged.Add(new GfxSurface
            {
                Material = original.Material, LightmapIndex = original.LightmapIndex,
                ReflectionProbeIndex = original.ReflectionProbeIndex, PrimaryLightIndex = original.PrimaryLightIndex, Flags = original.Flags,
                Triangles = new SrfTriangles
                {
                    BaseVertex = baseVertex, VertexLayerData = checked(baseVertex * WorldVertexCodec.LayerStride),
                    VertexCount = checked((ushort)vertices), TriCount = checked((ushort)triangles), BaseIndex = baseIndex
                }
            });
            mergedBounds.Add(new GfxSurfaceBounds { Bounds = GetBounds([minimum, maximum]) });
            mergedModels.Add(models[first]);
            first = end;
        }
        surfaces = merged.ToArray();
        bounds = mergedBounds.ToArray();
        indices = mergedIndices;
        models = mergedModels.ToArray();
    }

    private static bool SharesPortalSides(Plane[] planes, Vector3 center, Vector3 extent,
        Vector3 nextCenter, Vector3 nextExtent, Vector3 min, Vector3 max)
    {
        // Even two boxes on one side of an oblique cut can have a combined AABB that crosses it.
        Vector3 combinedCenter = (min + max) * 0.5f, combinedExtent = (max - min) * 0.5f;
        foreach (Plane plane in planes)
        {
            Vector3 absoluteNormal = Vector3.Abs(plane.Normal);
            int Side(Vector3 midpoint, Vector3 halfSize)
            {
                float distance = Plane.DotCoordinate(plane, midpoint);
                float radius = Vector3.Dot(absoluteNormal, halfSize) + BrushGeometry.PlaneTolerance;
                return distance > radius ? 1 : distance < -radius ? -1 : 0;
            }
            int side = Side(center, extent);
            if (Side(nextCenter, nextExtent) != side || Side(combinedCenter, combinedExtent) != side) return false;
        }
        return true;
    }

    private static IEnumerable<Vector3> PlacementBounds(MapDocument document, IReadOnlyDictionary<string, XModelSource> models)
    {
        foreach (MapEntity entity in document.Entities)
        {
            if (entity.TryGetOrigin(out Vector3 origin)) yield return origin;
            if (entity.ClassName != "misc_model") continue;
            string name = entity.Properties.GetValueOrDefault("model") ?? "";
            if (!models.TryGetValue(name, out var model))
                throw new InvalidDataException($"Static model '{name}' is unavailable for visibility cell bounds.");
            var bounds = XModelGeometry.EnclosingBounds(entity, model);
            yield return bounds.Min;
            yield return bounds.Max;
        }
    }

    private static Vector3 ToVector(Vec3 value) => new(value.X, value.Y, value.Z);

    internal static byte NearestProbe(Vector3 center, IReadOnlyList<GfxReflectionProbe> probes)
    {
        if (probes.Count == 1) return 0;
        int nearest = 1;
        float distance = float.PositiveInfinity;
        for (int index = 1; index < probes.Count; index++)
        {
            var probe = probes[index];
            float candidate = Vector3.DistanceSquared(center, new Vector3(probe.OffsetX, probe.OffsetY, probe.OffsetZ));
            if (candidate < distance) { distance = candidate; nearest = index; }
        }
        return checked((byte)nearest);
    }

    private static IEnumerable<Vector3> RenderBoundsVertices(MapRenderSurface surface, Matrix4x4 local)
    {
        foreach (Vector3 point in surface.Vertices)
        {
            Vector3 position = Vector3.Transform(point, local);
            yield return position - new Vector3(surface.Displacement);
            yield return position + new Vector3(surface.Displacement);
        }
    }

    private static Bounds GetBounds(IEnumerable<Vector3> vertices)
    {
        Vector3 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        foreach (Vector3 point in vertices)
        {
            minimum = Vector3.Min(minimum, point);
            maximum = Vector3.Max(maximum, point);
        }
        Vector3 midpoint = minimum * 0.5f + maximum * 0.5f;
        Vector3 halfSize = maximum * 0.5f - minimum * 0.5f;
        return new Bounds { MidPoint = ToVec3(midpoint), HalfSize = ToVec3(halfSize) };
    }

    private static byte ColorByte(float value) => checked((byte)MathF.Round(value * 255));

    private static Vec3 ToVec3(Vector3 value) => new() { X = value.X, Y = value.Y, Z = value.Z };
}
