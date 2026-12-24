using System.Numerics;

using IW4.Game.Assets.Image;
using IW4.Render.Execution;
using IW4.Render.Geometry;
using IW4.Render.Materials;
using IW4.Render.Techniques;
using IW4.Render.Textures;

namespace IW4.Render.Picking;

public static class MapRenderPicker
{
    private const int DefaultCandidateCount = 12;
    private const int DefaultCandidateSearchCount = 96;
    private const float UvAreaEpsilon = 0.000001f;

    public static IReadOnlyList<MapRenderPickCandidate> PickCandidates(
        MapRenderScene scene,
        RenderCamera camera,
        Vector2 screenPosition,
        Vector2 viewportSize,
        out MapRenderPickHit? nearestHit,
        bool includeUntexturedGeometry = true,
        bool includeCollision = false,
        int maxCount = DefaultCandidateCount,
        int nearestSearchCount = DefaultCandidateSearchCount)
    {
        nearestHit = null;
        if (viewportSize.X <= 0 || viewportSize.Y <= 0)
            return [];

        if (!TryMakeRay(camera, screenPosition, viewportSize, out Vector3 origin, out Vector3 direction))
            return [];

        // Ranking favors material priority. Selection keeps the first hit at the nearest distance.
        var candidates = maxCount > 0 ? new List<MapRenderPickCandidate>() : null;
        float nearestDistance = float.PositiveInfinity;
        MapRenderPickHit nearest = default;
        foreach (MapRenderTexturedBatch batch in scene.TexturedBatches)
            PickRanges(batch.Vertices, batch.Indices, MapRenderScene.TexturedVertexFloatCount,
                batch.PickRanges, ToMaterialInfo(batch), MapRenderPickCandidateLayer.Textured);
        foreach (MapRenderInstancedTexturedBatch batch in scene.InstancedTexturedBatches)
            PickInstances(batch.Vertices, batch.Indices, MapRenderScene.TexturedVertexFloatCount,
                batch.Instances, ToMaterialInfo(batch), MapRenderPickCandidateLayer.Textured);

        if (includeUntexturedGeometry)
        {
            PickRanges(scene.FallbackSolidVertices, scene.FallbackSolidIndices, MapRenderScene.VertexFloatCount,
                scene.FallbackSolidPickRanges, null, MapRenderPickCandidateLayer.FallbackSolid);
            PickRanges(scene.SolidVertices, scene.SolidIndices, MapRenderScene.VertexFloatCount,
                scene.SolidPickRanges, null, MapRenderPickCandidateLayer.UntexturedSolid);
            foreach (MapRenderInstancedSolidBatch batch in scene.InstancedSolidBatches)
                PickInstances(batch.Vertices, batch.Indices, MapRenderScene.VertexFloatCount,
                    batch.Instances, null, MapRenderPickCandidateLayer.UntexturedSolid);
        }

        if (includeCollision)
        {
            foreach (MapRenderPickTriangle triangle in scene.CollisionPickTriangles)
            {
                if (TryHitTriangle(origin, direction, triangle.P0, triangle.P1, triangle.P2, out float distance))
                    AddHit(ToHit(triangle, distance, origin + direction * distance), MapRenderPickCandidateLayer.Collision);
            }
        }

        if (float.IsFinite(nearestDistance))
            nearestHit = nearest;
        return candidates is null ? [] : RankCandidates(candidates, maxCount, nearestSearchCount);

        void PickRanges(float[] vertices, uint[] indices, int stride,
            IReadOnlyList<MapRenderPickRange> ranges, MapRenderPickMaterialInfo? material, MapRenderPickCandidateLayer layer)
        {
            foreach (MapRenderPickRange range in ranges)
            {
                if (TryPickRange(vertices, indices, stride, range, material, origin, direction,
                        ref nearestDistance, ref nearest, out MapRenderPickHit hit))
                    candidates?.Add(ToCandidate(hit, layer));
            }
        }

        void PickInstances(float[] vertices, uint[] indices, int stride,
            IReadOnlyList<MapRenderStaticModelInstance> instances, MapRenderPickMaterialInfo? material,
            MapRenderPickCandidateLayer layer)
        {
            foreach (MapRenderStaticModelInstance instance in instances)
            {
                if (TryPickInstanced(vertices, indices, stride, instance, material, origin, direction, out MapRenderPickHit hit))
                    AddHit(hit, layer);
            }
        }

        void AddHit(MapRenderPickHit hit, MapRenderPickCandidateLayer layer)
        {
            if (hit.Distance < nearestDistance)
            {
                nearestDistance = hit.Distance;
                nearest = hit;
            }
            candidates?.Add(ToCandidate(hit, layer));
        }
    }

    public static IReadOnlyList<MapRenderPickCandidate> FindNearbyCandidates(
        MapRenderScene scene,
        Vector3 position,
        bool includeUntexturedGeometry = true,
        bool includeCollision = false,
        int maxCount = DefaultCandidateCount,
        int nearestSearchCount = 256)
    {
        if (maxCount <= 0)
            return [];

        var candidates = new List<MapRenderPickCandidate>();
        foreach (MapRenderTexturedBatch batch in scene.TexturedBatches)
        {
            MapRenderPickMaterialInfo materialInfo = ToMaterialInfo(batch);
            foreach (MapRenderPickRange range in batch.PickRanges)
            {
                if (TryFindClosestRange(
                        batch.Vertices,
                        batch.Indices,
                        MapRenderScene.TexturedVertexFloatCount,
                        range,
                        materialInfo,
                        position,
                        out MapRenderPickHit hit))
                {
                    candidates.Add(ToCandidate(hit, MapRenderPickCandidateLayer.Textured));
                }
            }
        }
        foreach (MapRenderInstancedTexturedBatch batch in scene.InstancedTexturedBatches)
        {
            MapRenderPickMaterialInfo materialInfo = ToMaterialInfo(batch);
            foreach (MapRenderStaticModelInstance instance in batch.Instances)
            {
                if (TryFindClosestInstanced(
                        batch.Vertices,
                        batch.Indices,
                        MapRenderScene.TexturedVertexFloatCount,
                        instance,
                        materialInfo,
                        position,
                        out MapRenderPickHit hit))
                {
                    candidates.Add(ToCandidate(hit, MapRenderPickCandidateLayer.Textured));
                }
            }
        }

        if (includeUntexturedGeometry)
        {
            foreach (MapRenderPickRange range in scene.FallbackSolidPickRanges)
            {
                if (TryFindClosestRange(
                        scene.FallbackSolidVertices,
                        scene.FallbackSolidIndices,
                        MapRenderScene.VertexFloatCount,
                        range,
                        null,
                        position,
                        out MapRenderPickHit hit))
                {
                    candidates.Add(ToCandidate(hit, MapRenderPickCandidateLayer.FallbackSolid));
                }
            }

            foreach (MapRenderPickRange range in scene.SolidPickRanges)
            {
                if (TryFindClosestRange(
                        scene.SolidVertices,
                        scene.SolidIndices,
                        MapRenderScene.VertexFloatCount,
                        range,
                        null,
                        position,
                        out MapRenderPickHit hit))
                {
                    candidates.Add(ToCandidate(hit, MapRenderPickCandidateLayer.UntexturedSolid));
                }
            }

            foreach (MapRenderInstancedSolidBatch batch in scene.InstancedSolidBatches)
            {
                foreach (MapRenderStaticModelInstance instance in batch.Instances)
                {
                    if (TryFindClosestInstanced(
                            batch.Vertices,
                            batch.Indices,
                            MapRenderScene.VertexFloatCount,
                            instance,
                            null,
                            position,
                            out MapRenderPickHit hit))
                    {
                        candidates.Add(ToCandidate(hit, MapRenderPickCandidateLayer.UntexturedSolid));
                    }
                }
            }
        }

        if (includeCollision)
        {
            foreach (MapRenderPickTriangle triangle in scene.CollisionPickTriangles)
            {
                Vector3 closest = ClosestPointOnTriangle(position, triangle.P0, triangle.P1, triangle.P2);
                float distance = Vector3.Distance(position, closest);
                candidates.Add(ToCandidate(ToHit(triangle, distance, closest), MapRenderPickCandidateLayer.Collision));
            }
        }

        return RankCandidates(candidates, maxCount, nearestSearchCount);
    }

    private static IReadOnlyList<MapRenderPickCandidate> RankCandidates(
        List<MapRenderPickCandidate> candidates,
        int maxCount,
        int nearestSearchCount)
    {
        int searchCount = Math.Max(maxCount, nearestSearchCount);
        return candidates
            .OrderBy(candidate => candidate.Hit.Distance)
            .ThenBy(candidate => candidate.Hit.SurfaceIndex)
            .Take(searchCount)
            .Select((candidate, index) => candidate with { DistanceRank = index + 1 })
            .OrderByDescending(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.DistanceRank)
            .ThenBy(candidate => candidate.Hit.SurfaceIndex)
            .Take(maxCount)
            .ToArray();
    }

    private static bool TryMakeRay(
        RenderCamera camera,
        Vector2 screenPosition,
        Vector2 viewportSize,
        out Vector3 origin,
        out Vector3 direction)
    {
        float aspect = viewportSize.X / viewportSize.Y;
        float x = screenPosition.X / viewportSize.X * 2f - 1f;
        float y = 1f - screenPosition.Y / viewportSize.Y * 2f;
        float halfHeight = MathF.Tan(camera.FieldOfViewRadians * 0.5f);
        origin = camera.Position;
        Vector3 ray = camera.Forward + camera.Right * (x * halfHeight * aspect) + camera.Up * (y * halfHeight);
        if (ray == Vector3.Zero)
        {
            direction = default;
            return false;
        }

        direction = Vector3.Normalize(ray);
        return true;
    }

    private static bool TryPickRange(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        MapRenderPickRange range,
        MapRenderPickMaterialInfo? materialInfo,
        Vector3 origin,
        Vector3 direction,
        ref float nearestDistance,
        ref MapRenderPickHit nearest,
        out MapRenderPickHit hit)
    {
        hit = default;
        float bestDistance = float.PositiveInfinity;
        int endIndex = Math.Min(indices.Length, range.FirstIndex + range.IndexCount);
        for (int index = range.FirstIndex; index + 2 < endIndex; index += 3)
        {
            if (!TryReadTriangle(vertices, indices, vertexFloatCount, index, out Vector3 p0, out Vector3 p1, out Vector3 p2) ||
                !TryHitTriangle(origin, direction, p0, p1, p2, out float distance) ||
                distance >= bestDistance)
            {
                continue;
            }

            bestDistance = distance;
            int triangleIndex = (index - range.FirstIndex) / 3;
            MapRenderPickTriangleTexCoords? texCoords = ReadOptionalTexCoords(vertices, indices, vertexFloatCount, index);
            hit = new MapRenderPickHit(
                range.Kind,
                range.ObjectIndex,
                range.SurfaceIndex,
                triangleIndex,
                range.Name,
                distance,
                origin + direction * distance,
                materialInfo,
                texCoords,
                range.AuthoredMaterialName);

            // Preserve the scene-wide triangle comparison even for non-finite ranges.
            if (distance >= nearestDistance) continue;
            nearestDistance = distance;
            nearest = hit;
        }
        return float.IsFinite(bestDistance);
    }

    private static bool TryPickInstanced(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        MapRenderStaticModelInstance instance,
        MapRenderPickMaterialInfo? materialInfo,
        Vector3 origin,
        Vector3 direction,
        out MapRenderPickHit hit)
    {
        hit = default;
        float bestDistance = float.PositiveInfinity;
        int bestIndex = -1;
        for (int index = 0; index + 2 < indices.Length; index += 3)
        {
            if (!TryReadTriangle(vertices, indices, vertexFloatCount, index, out Vector3 local0, out Vector3 local1, out Vector3 local2))
                continue;

            Vector3 p0 = TransformStaticPosition(instance, local0);
            Vector3 p1 = TransformStaticPosition(instance, local1);
            Vector3 p2 = TransformStaticPosition(instance, local2);
            if (!TryHitTriangle(origin, direction, p0, p1, p2, out float distance) || distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
        }

        if (bestIndex < 0)
            return false;

        MapRenderPickTriangleTexCoords? texCoords = ReadOptionalTexCoords(vertices, indices, vertexFloatCount, bestIndex);
        hit = new MapRenderPickHit(
            MapRenderPickKind.StaticModel,
            instance.ObjectIndex,
            instance.SurfaceIndex,
            bestIndex / 3,
            instance.Name,
            bestDistance,
            origin + direction * bestDistance,
            materialInfo,
            texCoords,
            instance.AuthoredMaterialName);
        return true;
    }

    private static bool TryFindClosestInstanced(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        MapRenderStaticModelInstance instance,
        MapRenderPickMaterialInfo? materialInfo,
        Vector3 position,
        out MapRenderPickHit hit)
    {
        hit = default;
        if (!TryFindClosestTriangle(vertices, indices, vertexFloatCount, 0, indices.Length,
                position, in instance, transform: true,
                out int bestIndex, out float bestDistanceSquared, out Vector3 bestPosition))
            return false;

        MapRenderPickTriangleTexCoords? texCoords = ReadOptionalTexCoords(vertices, indices, vertexFloatCount, bestIndex);
        hit = new MapRenderPickHit(
            MapRenderPickKind.StaticModel,
            instance.ObjectIndex,
            instance.SurfaceIndex,
            bestIndex / 3,
            instance.Name,
            MathF.Sqrt(bestDistanceSquared),
            bestPosition,
            materialInfo,
            texCoords,
            instance.AuthoredMaterialName);
        return true;
    }

    private static Vector3 TransformStaticPosition(in MapRenderStaticModelInstance instance, Vector3 local)
    {
        var position = new Vector4(local, 1f);
        return new Vector3(
            Vector4.Dot(instance.TransformRow0, position),
            Vector4.Dot(instance.TransformRow1, position),
            Vector4.Dot(instance.TransformRow2, position));
    }

    private static bool TryFindClosestRange(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        MapRenderPickRange range,
        MapRenderPickMaterialInfo? materialInfo,
        Vector3 position,
        out MapRenderPickHit hit)
    {
        hit = default;
        MapRenderStaticModelInstance noInstance = default;
        int endIndex = Math.Min(indices.Length, range.FirstIndex + range.IndexCount);
        if (!TryFindClosestTriangle(vertices, indices, vertexFloatCount, range.FirstIndex, endIndex,
                position, in noInstance, transform: false,
                out int bestIndex, out float bestDistanceSquared, out Vector3 bestPosition))
            return false;

        MapRenderPickTriangleTexCoords? texCoords = ReadOptionalTexCoords(vertices, indices, vertexFloatCount, bestIndex);
        hit = new MapRenderPickHit(
            range.Kind,
            range.ObjectIndex,
            range.SurfaceIndex,
            (bestIndex - range.FirstIndex) / 3,
            range.Name,
            MathF.Sqrt(bestDistanceSquared),
            bestPosition,
            materialInfo,
            texCoords,
            range.AuthoredMaterialName);
        return true;
    }

    private static bool TryFindClosestTriangle(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        int firstIndex,
        int endIndex,
        Vector3 position,
        in MapRenderStaticModelInstance instance,
        bool transform,
        out int bestIndex,
        out float bestDistanceSquared,
        out Vector3 bestPosition)
    {
        bestDistanceSquared = float.PositiveInfinity;
        bestIndex = -1;
        bestPosition = default;
        for (int index = firstIndex; index + 2 < endIndex; index += 3)
        {
            if (!TryReadTriangle(vertices, indices, vertexFloatCount, index, out Vector3 p0, out Vector3 p1, out Vector3 p2))
                continue;

            if (transform)
            {
                p0 = TransformStaticPosition(instance, p0);
                p1 = TransformStaticPosition(instance, p1);
                p2 = TransformStaticPosition(instance, p2);
            }

            Vector3 closest = ClosestPointOnTriangle(position, p0, p1, p2);
            float distanceSquared = Vector3.DistanceSquared(position, closest);
            if (distanceSquared >= bestDistanceSquared)
                continue;

            bestDistanceSquared = distanceSquared;
            bestIndex = index;
            bestPosition = closest;
        }

        return bestIndex >= 0 && float.IsFinite(bestDistanceSquared);
    }

    private static MapRenderPickTriangleTexCoords? ReadOptionalTexCoords(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        int indexOffset) =>
        vertexFloatCount == MapRenderScene.TexturedVertexFloatCount &&
        TryReadTriangleTexCoords(vertices, indices, indexOffset, out MapRenderPickTriangleTexCoords texCoords)
            ? texCoords
            : null;

    private static bool TryReadTriangle(
        float[] vertices,
        uint[] indices,
        int vertexFloatCount,
        int indexOffset,
        out Vector3 p0,
        out Vector3 p1,
        out Vector3 p2)
    {
        p0 = default;
        p1 = default;
        p2 = default;
        return TryReadPosition(vertices, vertexFloatCount, indices[indexOffset], out p0) &&
               TryReadPosition(vertices, vertexFloatCount, indices[indexOffset + 1], out p1) &&
               TryReadPosition(vertices, vertexFloatCount, indices[indexOffset + 2], out p2);
    }

    private static bool TryReadPosition(float[] vertices, int vertexFloatCount, uint vertexIndex, out Vector3 position)
    {
        position = default;
        ulong offset = (ulong)vertexIndex * (ulong)vertexFloatCount;
        if (offset + 2 >= (ulong)vertices.Length)
            return false;

        int i = (int)offset;
        position = new Vector3(vertices[i], vertices[i + 1], vertices[i + 2]);
        return true;
    }

    private static bool TryReadTriangleTexCoords(
        float[] vertices,
        uint[] indices,
        int indexOffset,
        out MapRenderPickTriangleTexCoords texCoords)
    {
        texCoords = default;
        return TryReadTexCoords(vertices, indices[indexOffset], out Vector2 uv0, out Vector2 lightmapUv0) &&
               TryReadTexCoords(vertices, indices[indexOffset + 1], out Vector2 uv1, out Vector2 lightmapUv1) &&
               TryReadTexCoords(vertices, indices[indexOffset + 2], out Vector2 uv2, out Vector2 lightmapUv2) &&
               SetTexCoords(uv0, uv1, uv2, lightmapUv0, lightmapUv1, lightmapUv2, out texCoords);
    }

    private static bool TryReadTexCoords(float[] vertices, uint vertexIndex, out Vector2 uv, out Vector2 lightmapUv)
    {
        uv = default;
        lightmapUv = default;
        const int stride = MapRenderScene.TexturedVertexFloatCount;
        ulong offset = (ulong)vertexIndex * stride;
        if (offset + MapRenderScene.TexturedVertexFloatCount - 1 >= (ulong)vertices.Length)
            return false;

        int i = (int)offset;
        uv = new Vector2(vertices[i + 3], vertices[i + 4]);
        lightmapUv = new Vector2(
            vertices[i + MapRenderScene.TexturedLightmapUvOffset],
            vertices[i + MapRenderScene.TexturedLightmapUvOffset + 1]);
        return true;
    }

    private static bool SetTexCoords(
        Vector2 uv0,
        Vector2 uv1,
        Vector2 uv2,
        Vector2 lightmapUv0,
        Vector2 lightmapUv1,
        Vector2 lightmapUv2,
        out MapRenderPickTriangleTexCoords texCoords)
    {
        texCoords = new MapRenderPickTriangleTexCoords(uv0, uv1, uv2, lightmapUv0, lightmapUv1, lightmapUv2);
        return true;
    }

    private static bool TryHitTriangle(
        Vector3 origin,
        Vector3 direction,
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        out float distance)
    {
        const float epsilon = 0.000001f;
        distance = 0f;
        Vector3 edge1 = p1 - p0;
        Vector3 edge2 = p2 - p0;
        Vector3 h = Vector3.Cross(direction, edge2);
        float a = Vector3.Dot(edge1, h);
        if (MathF.Abs(a) < epsilon)
            return false;

        float f = 1f / a;
        Vector3 s = origin - p0;
        float u = f * Vector3.Dot(s, h);
        if (u < 0f || u > 1f)
            return false;

        Vector3 q = Vector3.Cross(s, edge1);
        float v = f * Vector3.Dot(direction, q);
        if (v < 0f || u + v > 1f)
            return false;

        float t = f * Vector3.Dot(edge2, q);
        if (t <= epsilon)
            return false;

        distance = t;
        return true;
    }

    private static MapRenderPickHit ToHit(MapRenderPickTriangle triangle, float distance, Vector3 position)
    {
        return new MapRenderPickHit(
            triangle.Kind,
            triangle.ObjectIndex,
            triangle.SurfaceIndex,
            triangle.TriangleIndex,
            triangle.Name,
            distance,
            position,
            null);
    }

    private static MapRenderPickCandidate ToCandidate(MapRenderPickHit hit, MapRenderPickCandidateLayer layer)
    {
        MapRenderPickMaterialInfo? material = hit.Material;
        bool isTextured = material is not null;
        bool isCameraColorCandidate = material is not null && MaterialPassClassifier.CanSubmitToCameraColor(material.PassClass);
        bool isFallbackMaterialCandidate = material?.PassClass is
            "GenericMaterialFallback" or "MaterialColor" or "AuthoredMaterialCandidate";
        bool hasColorSemantic = material?.TextureSemantic ==
            (byte)TextureSemantic.ColorMap;
        float uvArea = hit.TexCoords is { } texCoords ? UvArea(texCoords) : 0f;
        bool hasNonDegenerateUv = uvArea > UvAreaEpsilon;

        int priority = layer switch
        {
            MapRenderPickCandidateLayer.Textured => 100,
            MapRenderPickCandidateLayer.FallbackSolid => 25,
            MapRenderPickCandidateLayer.UntexturedSolid => 10,
            _ => 0
        };
        if (isCameraColorCandidate)
            priority += hasColorSemantic ? 360 : 80;
        if (isFallbackMaterialCandidate)
            priority += 260;
        if (hasColorSemantic)
            priority += 360;
        if (hasNonDegenerateUv)
            priority += 360;
        else if (isTextured)
            priority -= 260;
        if (material?.UnresolvedCodeSamplerCount == 0)
            priority += 40;

        string reason = string.Join(
            ",",
            new[]
            {
                isCameraColorCandidate ? "camera-color" : null,
                isFallbackMaterialCandidate ? "material-fallback" : null,
                hasColorSemantic ? "color-semantic" : null,
                hasNonDegenerateUv ? "nondegenerate-uv" : "degenerate-or-solid",
                layer.ToString()
            }.Where(value => !string.IsNullOrWhiteSpace(value)));

        return new MapRenderPickCandidate(
            hit,
            layer,
            DistanceRank: 0,
            priority,
            isTextured,
            isCameraColorCandidate,
            isFallbackMaterialCandidate,
            hasColorSemantic,
            hasNonDegenerateUv,
            uvArea,
            reason);
    }

    private static float UvArea(MapRenderPickTriangleTexCoords texCoords)
    {
        Vector2 edge0 = texCoords.Uv1 - texCoords.Uv0;
        Vector2 edge1 = texCoords.Uv2 - texCoords.Uv0;
        return MathF.Abs(edge0.X * edge1.Y - edge0.Y * edge1.X) * 0.5f;
    }

    private static Vector3 ClosestPointOnTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a;
        Vector3 ac = c - a;
        Vector3 ap = point - a;
        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f)
            return a;

        Vector3 bp = point - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3)
            return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            return a + ab * v;
        }

        Vector3 cp = point - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6)
            return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            return a + ac * w;
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
        {
            float w = (d4 - d3) / (d4 - d3 + d5 - d6);
            return b + (c - b) * w;
        }

        float denominator = 1f / (va + vb + vc);
        float vFace = vb * denominator;
        float wFace = vc * denominator;
        return a + ab * vFace + ac * wFace;
    }

    private static MapRenderPickMaterialInfo ToMaterialInfo(MapRenderTexturedBatch batch)
    {
        return ToMaterialInfo(
            batch.Pass,
            batch.PrimarySampler,
            batch.Texture,
            batch.UnresolvedCodeSamplerCount,
            batch.ColorLayers,
            batch.MaterialSamplers.Select(binding => binding.Binding).ToArray(),
            batch.ShaderExecution,
            batch.ShaderExecutionStatus,
            batch.UvRoute,
            batch.State);
    }

    private static MapRenderPickMaterialInfo ToMaterialInfo(MapRenderInstancedTexturedBatch batch)
    {
        return ToMaterialInfo(
            batch.Pass,
            batch.PrimarySampler,
            batch.Texture,
            batch.UnresolvedCodeSamplerCount,
            batch.ColorLayers,
            batch.MaterialSamplers.Select(binding => binding.Binding).ToArray(),
            batch.ShaderExecution,
            batch.ShaderExecution.ProgramExecutionStatus,
            batch.UvRoute,
            batch.State);
    }

    private static MapRenderPickMaterialInfo ToMaterialInfo(
        MaterialPassIdentity pass,
        MaterialSamplerIdentity primarySampler,
        Texture texture,
        int unresolvedCodeSamplerCount,
        IReadOnlyList<MaterialColorLayer> colorLayers,
        IReadOnlyList<MaterialSamplerBinding> materialSamplers,
        ShaderExecutionContract shaderExecution,
        string shaderExecutionStatus,
        UvRoute uvRoute,
        RenderState state)
    {
        RsxSamplerState sampler = texture.DecodedSamplerState;
        return new MapRenderPickMaterialInfo(
            pass.MaterialName,
            pass.TechniquePass.TechniqueSetName,
            pass.TechniquePass.TechniqueSlot,
            pass.TechniquePass.TechniqueName,
            pass.TechniquePass.PassClass,
            pass.TechniquePass.PassIndex,
            primarySampler.SamplerArgIndex,
            primarySampler.SamplerDest,
            primarySampler.SamplerHash,
            (byte)primarySampler.TextureSemantic,
            uvRoute.TexCoordSource,
            texture.Name,
            texture.Width,
            texture.Height,
            texture.Format,
            texture.SamplerState,
            sampler.RsxClampMax,
            sampler.MinLodControl,
            sampler.UseSrgbReads,
            sampler.RsxSamplerCachePayload,
            sampler.RsxTexEnablePayload,
            sampler.RsxTexFilterPayload,
            sampler.RsxTexWrapPayload,
            sampler.FilterClass,
            sampler.MipClass,
            sampler.MinFilter,
            sampler.MagFilter,
            sampler.MipFilter,
            sampler.MaxAnisotropy,
            sampler.AddressU,
            sampler.AddressV,
            sampler.AddressW,
            texture.RsxTextureCommandState,
            texture.HasTransparency,
            texture.MipLevels.Count,
            unresolvedCodeSamplerCount,
            colorLayers.Select(layer => new MapRenderPickColorLayerInfo(
                layer.LayerIndex,
                layer.Identity.SamplerArgIndex,
                layer.Identity.SamplerDest,
                layer.Identity.SamplerHash,
                (byte)layer.Identity.TextureSemantic,
                layer.Texture.Name,
                layer.BlendWeightComponent,
                layer.UvRoute)).ToArray(),
            materialSamplers.Select(binding => new MapRenderPickMaterialSamplerInfo(
                binding.Identity.SamplerArgIndex,
                binding.Identity.SamplerDest,
                binding.Identity.SamplerHash,
                (byte)binding.Identity.TextureSemantic,
                binding.TextureName,
                binding.UvRoute)).ToArray(),
            shaderExecution,
            shaderExecutionStatus,
            uvRoute,
            state);
    }
}
