using IW4.Formats.Codecs.D3dbsp;
using System.Buffers;
using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Geometry;
using IW4.Render.Shaders;
using IW4.Render.Transforms;

namespace IW4.Render.SceneBuilding;

public sealed partial class MapSceneBuilder
{
    private readonly record struct WorldSurfacePlacement(
        int BrushModelIndex,
        Vector3 GameOrigin,
        Vector3 RenderOrigin)
    {
        internal bool IsStaticDpvsSurface => BrushModelIndex == 0;
    }

    private static WorldSurfacePlacement?[]
        CreateWorldSurfacePlacements(
            GfxWorldAsset world,
            MapEntsAsset? mapEnts,
            PreparedDynamicEntities? dynamicEntities,
            out int staticSurfaceCount)
    {
        ArgumentNullException.ThrowIfNull(world);

        int surfaceCount = world.Dpvs.Surfaces.Count;
        if (surfaceCount != 0 && world.Models.Count == 0)
        {
            throw new InvalidDataException(
                $"GfxWorld '{world.Name}' has {surfaceCount} surfaces but no brush model zero.");
        }

        staticSurfaceCount = world.Models.Count == 0
            ? 0
            : world.Models[0].SurfaceCount;
        if (world.Models.Count != 0 &&
            world.Models[0].StartSurfIndex != 0)
        {
            throw new InvalidDataException(
                $"GfxWorld '{world.Name}' brush model zero starts at surface " +
                $"{world.Models[0].StartSurfIndex} instead of zero.");
        }
        if ((uint)staticSurfaceCount != world.Dpvs.StaticSurfaceCount ||
            staticSurfaceCount > surfaceCount)
        {
            throw new InvalidDataException(
                $"GfxWorld '{world.Name}' brush model zero owns " +
                $"{staticSurfaceCount} surfaces, but DPVS declares " +
                $"{world.Dpvs.StaticSurfaceCount} of {surfaceCount} total surfaces as static.");
        }

        var placements = new WorldSurfacePlacement?[surfaceCount];
        var staticPlacement = new WorldSurfacePlacement(
            BrushModelIndex: 0,
            GameOrigin: Vector3.Zero,
            RenderOrigin: Vector3.Zero);
        for (int surfaceIndex = 0;
             surfaceIndex < staticSurfaceCount;
             surfaceIndex++)
        {
            placements[surfaceIndex] = staticPlacement;
        }

        if (mapEnts is null && dynamicEntities is not { Brushes.Count: > 0 })
            return placements;

        IReadOnlyDictionary<int, Vector3> brushModelOrigins = mapEnts is null
            ? new Dictionary<int, Vector3>()
            : D3dbspMapEntsCodec.DecodeBrushModelOrigins(mapEnts);
        if (dynamicEntities is { Brushes.Count: > 0 })
            brushModelOrigins = dynamicEntities.IncludeBrushOrigins(brushModelOrigins);

        foreach ((int modelIndex, Vector3 gameOrigin) in
                 brushModelOrigins.OrderBy(entry => entry.Key))
        {
            if ((uint)modelIndex >= (uint)world.Models.Count)
            {
                throw new InvalidDataException(
                    $"GfxWorld '{world.Name}' MapEnts references brush model " +
                    $"*{modelIndex}, but only {world.Models.Count} render brush models exist.");
            }

            GfxBrushModel model = world.Models[modelIndex];
            if (model.SurfaceCount == 0)
                continue;

            int firstSurface = model.StartSurfIndex;
            int endSurface = checked(firstSurface + model.SurfaceCount);
            if (firstSurface < staticSurfaceCount ||
                endSurface > surfaceCount)
            {
                throw new InvalidDataException(
                    $"GfxWorld '{world.Name}' brush model *{modelIndex} owns surface range " +
                    $"[{firstSurface}, {endSurface}), outside the inline range " +
                    $"[{staticSurfaceCount}, {surfaceCount}).");
            }

            var placement = new WorldSurfacePlacement(
                modelIndex,
                gameOrigin,
                RenderCoordinateConverter.GameToRenderPosition(gameOrigin));
            for (int surfaceIndex = firstSurface;
                 surfaceIndex < endSurface;
                 surfaceIndex++)
            {
                if (placements[surfaceIndex].HasValue)
                {
                    throw new InvalidDataException(
                        $"GfxWorld '{world.Name}' brush model *{modelIndex} overlaps another " +
                        $"owner at surface {surfaceIndex}.");
                }
                placements[surfaceIndex] = placement;
            }
        }

        return placements;
    }

    private static PreparedWorldSurfaceGeometry[] PrepareWorldSurfaceGeometries(
        GfxWorldAsset gfxMap,
        byte[] vertexBytes,
        IReadOnlyList<ushort> sourceIndices)
    {
        ArgumentNullException.ThrowIfNull(gfxMap);
        ArgumentNullException.ThrowIfNull(vertexBytes);
        ArgumentNullException.ThrowIfNull(sourceIndices);

        int surfaceCount = gfxMap.Dpvs.Surfaces.Count;
        var prepared = new PreparedWorldSurfaceGeometry[surfaceCount];
        var failures = new Exception?[surfaceCount];
        Parallel.For(
            0,
            surfaceCount,
            new ParallelOptions
            {
                // Position/topology preparation allocates one retained result
                // per surface. Bound concurrent allocation just as texture
                // decoding is bounded, rather than scaling it to every core.
                MaxDegreeOfParallelism = Math.Min(
                    Environment.ProcessorCount,
                    4)
            },
            surfaceIndex =>
            {
                try
                {
                    prepared[surfaceIndex] =
                        PreparedWorldSurfaceGeometryFactory.Create(
                            surfaceIndex,
                            gfxMap.Dpvs.Surfaces[surfaceIndex],
                            vertexBytes,
                            sourceIndices);
                }
                catch (Exception exception)
                    when (exception is not OutOfMemoryException)
                {
                    failures[surfaceIndex] = exception;
                }
            });

        // Parallel preparation writes directly to surface-indexed slots. Scan in
        // ascending order so both failure selection and every later merge remain
        // deterministic regardless of worker scheduling.
        for (int surfaceIndex = 0; surfaceIndex < surfaceCount; surfaceIndex++)
        {
            if (failures[surfaceIndex] is Exception failure)
            {
                throw new InvalidOperationException(
                    $"World surface {surfaceIndex} geometry preparation failed.",
                    failure);
            }
            if (prepared[surfaceIndex] is null)
            {
                throw new InvalidOperationException(
                    $"World surface {surfaceIndex} geometry preparation produced no result.");
            }
        }

        return prepared;
    }

    private static int AddSolidSurface(
        PreparedWorldSurfaceGeometry prepared,
        Vector3 renderOrigin,
        List<float> vertices,
        List<uint> indices,
        Vector3 color,
        bool includeInBounds,
        ref RenderBounds bounds,
        out int skippedTriangles,
        out int readFailureTriangles,
        out int skyboxTriangles)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(indices);

        skippedTriangles = prepared.SolidSkippedTriangleCount;
        readFailureTriangles = prepared.SolidReadFailureTriangleCount;
        skyboxTriangles = prepared.SkyboxTriangleCount;
        if (prepared.SourceVertexCount <= 0)
            return 0;

        var destinationVertexIndices = new int[prepared.SourceVertexCount];
        Array.Fill(destinationVertexIndices, -1);

        foreach (PreparedWorldSurfaceTriangle triangle in prepared.Triangles)
        {
            Vector3 p0 = prepared.GetPosition(triangle.VertexSlot0) +
                renderOrigin;
            Vector3 p1 = prepared.GetPosition(triangle.VertexSlot1) +
                renderOrigin;
            Vector3 p2 = prepared.GetPosition(triangle.VertexSlot2) +
                renderOrigin;

            // Edge length is useful for classifying sky-scale geometry, but it
            // does not mean that an authored triangle is invalid. Keep the
            // triangle in the diagnostic geometry buffer; explicit sky
            // materials are excluded from camera framing by includeInBounds.

            indices.Add(GetOrAddSolidSurfaceVertex(triangle.VertexSlot0, p0));
            indices.Add(GetOrAddSolidSurfaceVertex(triangle.VertexSlot1, p1));
            indices.Add(GetOrAddSolidSurfaceVertex(triangle.VertexSlot2, p2));
        }

        if (includeInBounds)
            bounds = IncludeBounds(
                bounds,
                TranslateWorldSurfaceBounds(
                    prepared.Bounds,
                    renderOrigin));
        return prepared.SolidTriangleCount;

        uint GetOrAddSolidSurfaceVertex(int sourceVertexSlot, Vector3 position)
        {
            int destinationVertexIndex = destinationVertexIndices[sourceVertexSlot];
            if (destinationVertexIndex >= 0)
                return checked((uint)destinationVertexIndex);

            uint result = checked((uint)(vertices.Count / MapRenderScene.VertexFloatCount));
            AddVertex(vertices, position, color);
            destinationVertexIndices[sourceVertexSlot] = checked((int)result);
            return result;
        }
    }

    private static bool TryBuildTexturedSurface(
        GfxSurface surface,
        PreparedWorldSurfaceGeometry preparedGeometry,
        Vector3 gameOrigin,
        Vector3 renderOrigin,
        ReadOnlySpan<byte> vertexBytes,
        IReadOnlyList<PreparedColorLayer> colorLayers,
        IReadOnlyList<ShaderVertexInputBinding> rsxInputBindings,
        IReadOnlyList<byte> vertexLayerBytes,
        bool allowUvValueSanitization,
        out List<float> vertices,
        out List<float> rsxVertexInputs,
        out bool rsxVertexInputsReady,
        out string rsxVertexInputBlocker,
        out List<uint> indices,
        out int triangleCount,
        out int skippedTriangles,
        out int readFailureTriangles,
        out int skyboxTriangles,
        out int uvFailedTriangles,
        out int degenerateUvTriangles,
        out bool lightmapUvReady,
        out RenderBounds bounds,
        bool useGenericFallback)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(preparedGeometry);
        if (!preparedGeometry.Matches(surface))
        {
            throw new ArgumentException(
                "Prepared world geometry does not match the requested surface.",
                nameof(preparedGeometry));
        }

        int sourceVertexCount = preparedGeometry.SourceVertexCount;
        vertices = new List<float>(sourceVertexCount * MapRenderScene.TexturedVertexFloatCount);
        bool materializeRsxVertexInputs = rsxInputBindings.Count > 0 ||
            useGenericFallback;
        rsxVertexInputs = materializeRsxVertexInputs
            ? new List<float>(checked(
                sourceVertexCount *
                RsxVertexInputCount *
                RsxVertexInputComponentCount))
            : [];
        rsxVertexInputsReady = materializeRsxVertexInputs;
        var rsxVertexInputFailures = new SortedSet<string>(StringComparer.Ordinal);
        rsxVertexInputBlocker = string.Empty;
        indices = new List<uint>(preparedGeometry.SourceTriangleCount * 3);
        triangleCount = 0;
        skippedTriangles = 0;
        readFailureTriangles = 0;
        skyboxTriangles = 0;
        uvFailedTriangles = 0;
        degenerateUvTriangles = 0;
        lightmapUvReady = colorLayers.Count > 0 &&
            colorLayers[0].Decoder.HasLightmapTexCoord;
        bounds = RenderBounds.Empty;
        if (colorLayers.Count == 0 || sourceVertexCount <= 0)
            return false;

        skippedTriangles = preparedGeometry.SolidSkippedTriangleCount;
        readFailureTriangles =
            preparedGeometry.SourceTopologyReadFailureTriangleCount;
        uvFailedTriangles = preparedGeometry.PositionReadFailureTriangleCount;

        // Position, routed UV layers, blend weights, and any authorized RSX
        // inputs are properties of a surface vertex, not of each triangle that
        // references it. Preserve the source index domain and materialize each
        // destination vertex at most once. Keep all decoded RSX inputs in one
        // pooled surface slab so a vertex never owns a separate 16-vector array.
        Vector4[]? preparedRsxVertexInputs = materializeRsxVertexInputs
            ? ArrayPool<Vector4>.Shared.Rent(checked(sourceVertexCount * RsxVertexInputCount))
            : null;
        try
        {
            var preparedVertices = new PreparedWorldSurfaceVertex[sourceVertexCount];
            var preparedVertexReady = new bool[sourceVertexCount];
            for (int sourceVertexSlot = 0; sourceVertexSlot < sourceVertexCount; sourceVertexSlot++)
            {
                if (!preparedGeometry.TryGetPosition(
                        sourceVertexSlot,
                        out Vector3 position))
                {
                    continue;
                }
                position += renderOrigin;

                Span<Vector4> rsxInputDestination = preparedRsxVertexInputs is null
                    ? Span<Vector4>.Empty
                    : preparedRsxVertexInputs.AsSpan(
                        checked(sourceVertexSlot * RsxVertexInputCount),
                        RsxVertexInputCount);
                preparedVertexReady[sourceVertexSlot] = TryPrepareWorldSurfaceVertex(
                    surface,
                    preparedGeometry.GetSourceVertexIndex(sourceVertexSlot),
                    position,
                    gameOrigin,
                    vertexBytes,
                    vertexLayerBytes,
                    colorLayers,
                    rsxInputBindings,
                    allowUvValueSanitization,
                    useGenericFallback,
                    materializeRsxVertexInputs,
                    rsxInputDestination,
                    out preparedVertices[sourceVertexSlot]);
            }

            var destinationVertexIndices = new int[sourceVertexCount];
            Array.Fill(destinationVertexIndices, -1);

            foreach (PreparedWorldSurfaceTriangle triangle in preparedGeometry.Triangles)
            {
                int vertexSlot0 = triangle.VertexSlot0;
                int vertexSlot1 = triangle.VertexSlot1;
                int vertexSlot2 = triangle.VertexSlot2;

                if (!preparedVertexReady[vertexSlot0] ||
                    !preparedVertexReady[vertexSlot1] ||
                    !preparedVertexReady[vertexSlot2])
                {
                    uvFailedTriangles++;
                    skippedTriangles++;
                    continue;
                }

                ref readonly PreparedWorldSurfaceVertex vertex0 = ref preparedVertices[vertexSlot0];
                ref readonly PreparedWorldSurfaceVertex vertex1 = ref preparedVertices[vertexSlot1];
                ref readonly PreparedWorldSurfaceVertex vertex2 = ref preparedVertices[vertexSlot2];
                lightmapUvReady &=
                    vertex0.LightmapUvReady &&
                    vertex1.LightmapUvReady &&
                    vertex2.LightmapUvReady;
                if (triangle.IsSkyboxScale)
                    skyboxTriangles++;

                if (vertex0.UvSanitized || vertex1.UvSanitized || vertex2.UvSanitized)
                    uvFailedTriangles++;

                if (IsDegenerateTextureMapping(
                        vertex0.Position,
                        vertex1.Position,
                        vertex2.Position,
                        vertex0.PrimaryUv,
                        vertex1.PrimaryUv,
                        vertex2.PrimaryUv))
                {
                    degenerateUvTriangles++;
                }

                indices.Add(GetOrAddPreparedWorldSurfaceVertex(
                    vertexSlot0,
                    in vertex0,
                    preparedRsxVertexInputs,
                    destinationVertexIndices,
                    vertices,
                    rsxVertexInputs,
                    materializeRsxVertexInputs,
                    ref rsxVertexInputsReady,
                    rsxVertexInputFailures));
                indices.Add(GetOrAddPreparedWorldSurfaceVertex(
                    vertexSlot1,
                    in vertex1,
                    preparedRsxVertexInputs,
                    destinationVertexIndices,
                    vertices,
                    rsxVertexInputs,
                    materializeRsxVertexInputs,
                    ref rsxVertexInputsReady,
                    rsxVertexInputFailures));
                indices.Add(GetOrAddPreparedWorldSurfaceVertex(
                    vertexSlot2,
                    in vertex2,
                    preparedRsxVertexInputs,
                    destinationVertexIndices,
                    vertices,
                    rsxVertexInputs,
                    materializeRsxVertexInputs,
                    ref rsxVertexInputsReady,
                    rsxVertexInputFailures));
                bounds = bounds
                    .Include(vertex0.Position)
                    .Include(vertex1.Position)
                    .Include(vertex2.Position);
                triangleCount++;
            }

            if (!rsxVertexInputsReady ||
                rsxVertexInputs.Count != checked(
                    (vertices.Count / MapRenderScene.TexturedVertexFloatCount) *
                    RsxVertexInputCount *
                    RsxVertexInputComponentCount))
            {
                rsxVertexInputsReady = false;
                rsxVertexInputs.Clear();
            }
            rsxVertexInputBlocker = !materializeRsxVertexInputs
                ? "RSX_VERTEX_INPUT_PAYLOAD_NOT_AVAILABLE_FOR_GENERIC_FALLBACK"
                : rsxVertexInputsReady
                ? string.Empty
                : rsxVertexInputFailures.Count == 0
                    ? "RSX_VERTEX_INPUT_PAYLOAD_COUNT_MISMATCH"
                    : string.Join('|', rsxVertexInputFailures);

            return triangleCount > 0;
        }
        finally
        {
            if (preparedRsxVertexInputs is not null)
                ArrayPool<Vector4>.Shared.Return(preparedRsxVertexInputs, clearArray: false);
        }
    }

    private static bool TryPrepareWorldSurfaceVertex(
        GfxSurface surface,
        int surfaceVertexIndex,
        Vector3 position,
        Vector3 gameOrigin,
        ReadOnlySpan<byte> vertexBytes,
        IReadOnlyList<byte> vertexLayerBytes,
        IReadOnlyList<PreparedColorLayer> colorLayers,
        IReadOnlyList<ShaderVertexInputBinding> rsxInputBindings,
        bool allowUvValueSanitization,
        bool useGenericFallback,
        bool materializeRsxVertexInputs,
        Span<Vector4> rsxInputDestination,
        out PreparedWorldSurfaceVertex preparedVertex)
    {
        preparedVertex = default;
        Span<Vector2> layerUvs = stackalloc Vector2[MapRenderScene.MaxColorLayerCount];
        int layerCount = Math.Min(colorLayers.Count, MapRenderScene.MaxColorLayerCount);
        bool anySanitized = false;
        for (int layerIndex = 0; layerIndex < layerCount; layerIndex++)
        {
            if (!colorLayers[layerIndex].Decoder.TryReadTexCoord(surface, surfaceVertexIndex, out Vector2 raw) ||
                !TryPrepareTexCoord(raw, allowUvValueSanitization, out Vector2 value, out bool sanitized))
            {
                return false;
            }

            layerUvs[layerIndex] = value;
            anySanitized |= sanitized;
        }

        if (layerCount == 0)
            return false;

        colorLayers[0].Decoder.TryReadBlendWeights(surface, surfaceVertexIndex, out Vector4 blendWeights);
        bool lightmapUvReady = colorLayers[0].Decoder.TryReadLightmapTexCoord(
            surface,
            surfaceVertexIndex,
            out Vector2 lightmapUv);
        if (!lightmapUvReady)
            lightmapUv = Vector2.Zero;
        if (!colorLayers[0].Decoder.TryReadNormal(
                surface,
                surfaceVertexIndex,
                out Vector3 normal))
        {
            normal = Vector3.Zero;
        }
        bool rsxInputsReady = false;
        string rsxInputBlocker = string.Empty;
        if (materializeRsxVertexInputs)
        {
            if (useGenericFallback)
            {
                rsxInputsReady = TryBuildGenericRsxVertexInputs(
                    rsxInputDestination,
                    position,
                    layerUvs[0],
                    out rsxInputBlocker);
            }
            else
            {
                rsxInputsReady = TryReadRsxVertexInputs(
                    vertexBytes,
                    vertexLayerBytes,
                    surface,
                    surfaceVertexIndex,
                    rsxInputBindings,
                    gameOrigin,
                    rsxInputDestination,
                    out rsxInputBlocker);
            }
        }

        preparedVertex = new PreparedWorldSurfaceVertex(
            position,
            layerUvs[0],
            layerCount > 1 ? layerUvs[1] : layerUvs[0],
            layerCount > 2 ? layerUvs[2] : layerUvs[0],
            layerCount > 3 ? layerUvs[3] : layerUvs[0],
            layerCount > 4 ? layerUvs[4] : layerUvs[0],
            blendWeights,
            lightmapUv,
            lightmapUvReady,
            normal,
            anySanitized,
            rsxInputsReady,
            rsxInputBlocker);
        return true;
    }

    private static void AddPreparedWorldSurfaceVertex(
        List<float> vertices,
        in PreparedWorldSurfaceVertex vertex)
    {
        vertices.Add(vertex.Position.X);
        vertices.Add(vertex.Position.Y);
        vertices.Add(vertex.Position.Z);
        vertices.Add(vertex.Uv0.X);
        vertices.Add(vertex.Uv0.Y);
        vertices.Add(vertex.Uv1.X);
        vertices.Add(vertex.Uv1.Y);
        vertices.Add(vertex.Uv2.X);
        vertices.Add(vertex.Uv2.Y);
        vertices.Add(vertex.Uv3.X);
        vertices.Add(vertex.Uv3.Y);
        vertices.Add(vertex.Uv4.X);
        vertices.Add(vertex.Uv4.Y);
        vertices.Add(vertex.BlendWeights.X);
        vertices.Add(vertex.BlendWeights.Y);
        vertices.Add(vertex.BlendWeights.Z);
        vertices.Add(vertex.BlendWeights.W);
        vertices.Add(vertex.LightmapUv.X);
        vertices.Add(vertex.LightmapUv.Y);
        vertices.Add(vertex.Normal.X);
        vertices.Add(vertex.Normal.Y);
        vertices.Add(vertex.Normal.Z);
    }

    private static uint GetOrAddPreparedWorldSurfaceVertex(
        int sourceVertexSlot,
        in PreparedWorldSurfaceVertex preparedVertex,
        Vector4[]? preparedRsxVertexInputs,
        int[] destinationVertexIndices,
        List<float> vertices,
        List<float> rsxVertexInputs,
        bool materializeRsxVertexInputs,
        ref bool rsxVertexInputsReady,
        ISet<string> rsxVertexInputFailures)
    {
        int destinationVertexIndex = destinationVertexIndices[sourceVertexSlot];
        if (destinationVertexIndex >= 0)
            return checked((uint)destinationVertexIndex);

        uint result = checked((uint)(vertices.Count / MapRenderScene.TexturedVertexFloatCount));
        AddPreparedWorldSurfaceVertex(vertices, in preparedVertex);
        if (materializeRsxVertexInputs)
        {
            if (preparedVertex.RsxInputsReady && preparedRsxVertexInputs is not null)
            {
                AddRsxVertexInputs(
                    rsxVertexInputs,
                    preparedRsxVertexInputs.AsSpan(
                        checked(sourceVertexSlot * RsxVertexInputCount),
                        RsxVertexInputCount));
            }
            else
            {
                rsxVertexInputsReady = false;
                if (!string.IsNullOrEmpty(preparedVertex.RsxInputBlocker))
                    rsxVertexInputFailures.Add(preparedVertex.RsxInputBlocker);
            }
        }

        destinationVertexIndices[sourceVertexSlot] = checked((int)result);
        return result;
    }

    private static bool TryReadRsxVertexInputs(
        ReadOnlySpan<byte> stream0,
        IReadOnlyList<byte> stream1,
        GfxSurface surface,
        int surfaceVertexIndex,
        IReadOnlyList<ShaderVertexInputBinding> bindings,
        Vector3 gameOrigin,
        Span<Vector4> values,
        out string blocker)
    {
        if (values.Length != RsxVertexInputCount)
        {
            throw new ArgumentException(
                $"RSX vertex input destination must contain exactly {RsxVertexInputCount} values.",
                nameof(values));
        }

        values.Fill(DefaultRsxVertexInput);
        blocker = string.Empty;
        foreach (ShaderVertexInputBinding binding in bindings)
        {
            int destination = (byte)binding.Destination;
            if (destination >= values.Length)
            {
                blocker = $"dest0x{destination:X2}:OUT_OF_RANGE";
                return false;
            }
            if (binding.IsDisabledDefaultAttribute)
            {
                values[destination] = DefaultRsxVertexInput;
                continue;
            }

            int streamBase = binding.StreamIndex switch
            {
                0 => checked(surface.Triangles.BaseVertex * WorldVertexLayout.WorldVertexStride),
                1 => surface.Triangles.VertexLayerData,
                _ => -1
            };
            if (streamBase < 0)
            {
                blocker = $"dest0x{destination:X2}:STREAM{binding.StreamIndex}_UNAVAILABLE";
                return false;
            }
            int offset = checked(streamBase + surfaceVertexIndex * binding.Stride + binding.Offset);
            bool decoded = binding.StreamIndex == 0
                ? RsxVertexElementDecoder.TryDecode(
                    stream0, offset, binding.ComponentCount, binding.RsxType, out Vector4 value, out string decodeBlocker)
                : RsxVertexElementDecoder.TryDecode(
                    stream1, offset, binding.ComponentCount, binding.RsxType, out value, out decodeBlocker, "STREAM1");
            if (!decoded)
            {
                blocker = $"dest0x{destination:X2}:{decodeBlocker}:offset0x{offset:X}";
                return false;
            }
            values[destination] =
                binding.Source == MaterialStreamSource.Position
                    ? value with
                    {
                        X = value.X + gameOrigin.X,
                        Y = value.Y + gameOrigin.Y,
                        Z = value.Z + gameOrigin.Z
                    }
                    : value;
        }
        return bindings.Count > 0;
    }

    private static RenderBounds TranslateWorldSurfaceBounds(
        RenderBounds bounds,
        Vector3 renderOrigin) =>
        bounds.IsValid
            ? new RenderBounds(
                bounds.Min + renderOrigin,
                bounds.Max + renderOrigin)
            : RenderBounds.Empty;

    private static void AddRsxVertexInputs(
        List<float> destination,
        ReadOnlySpan<Vector4> inputs)
    {
        if (inputs.Length != RsxVertexInputCount)
        {
            throw new ArgumentException(
                $"RSX vertex input source must contain exactly {RsxVertexInputCount} values.",
                nameof(inputs));
        }

        for (int index = 0; index < RsxVertexInputCount; index++)
        {
            Vector4 value = inputs[index];
            destination.Add(value.X);
            destination.Add(value.Y);
            destination.Add(value.Z);
            destination.Add(value.W);
        }
    }

    private static bool IsDegenerateTextureMapping(
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        Vector2 uv0,
        Vector2 uv1,
        Vector2 uv2)
    {
        float worldArea2 = Vector3.Cross(p1 - p0, p2 - p0).Length();
        if (worldArea2 <= MinTexturedWorldTriangleArea2)
            return false;

        float uvArea2 = MathF.Abs(
            (uv1.X - uv0.X) * (uv2.Y - uv0.Y) -
            (uv1.Y - uv0.Y) * (uv2.X - uv0.X));
        return uvArea2 <= MinTexturedUvTriangleArea2;
    }
}
