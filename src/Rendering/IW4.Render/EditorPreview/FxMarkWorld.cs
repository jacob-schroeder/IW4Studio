using System.Numerics;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.Material;
using IW4.Render.Geometry;
using IW4.Render.Materials;
using IW4.Render.Textures;

namespace IW4.Render.EditorPreview;

// Static world receivers share the same validated triangles as the map draws.
internal sealed class FxMarkWorld
{
    private const int MaximumVertices = 255 * 3;
    private readonly List<(MapRenderTexturedBatch Batch, MapRenderPickRange Range, RenderBounds Bounds,
        MaterialSurfaceTypeBits Types, byte Page)> _receivers = [];
    private readonly HashSet<string> _materials = new(StringComparer.Ordinal);
    internal IReadOnlySet<string> Materials => _materials;
    internal IReadOnlyDictionary<byte, MapRenderWorldMaterialSamplerBinding> Lightmaps { get; }

    internal FxMarkWorld(GfxWorldAsset world, IReadOnlyList<MapRenderTexturedBatch> batches)
    {
        var lightmaps = new Dictionary<byte, MapRenderWorldMaterialSamplerBinding>();
        var seen = new HashSet<int>();
        foreach (var batch in batches)
        {
            foreach (var sampler in batch.MaterialSamplers)
                if (sampler.RuntimeTextureIdentity is { Kind: MapRenderWorldRuntimeTextureKind.SecondaryLightmap } page &&
                    sampler.Binding.Texture is not null)
                    lightmaps.TryAdd(page.Ordinal, sampler);

            foreach (var range in batch.PickRanges)
            {
                int index = range.SurfaceIndex;
                if (range.Kind != MapRenderPickKind.GfxSurface || (uint)index >= world.Dpvs.SurfaceBounds.Count ||
                    !seen.Add(index)) continue;
                var surface = world.Dpvs.Surfaces[index];
                // default_mp.elf 0x35E6E0 excludes both no-mark bits before matching the surface mask.
                if (surface.Material?.Info is not { } info ||
                    (info.GameFlags & MaterialGameFlags.MarkReceiverExclusionMask) != 0) continue;
                var bounds = world.Dpvs.SurfaceBounds[index].Bounds;
                Vector3 center = new(bounds.MidPoint.X, bounds.MidPoint.Y, bounds.MidPoint.Z);
                Vector3 half = new(bounds.HalfSize.X, bounds.HalfSize.Y, bounds.HalfSize.Z);
                _receivers.Add((batch, range, new RenderBounds(center - half, center + half),
                    info.SurfaceTypeBits, surface.LightmapIndex));
            }
        }
        Lightmaps = lightmaps;
    }

    internal FxVisualNode Register(FxElemMarkVisuals pair)
    {
        // FX_ImpactMark receives the world material at +4 and the model material at +0.
        // Keep missing slots so the other visuals retain their authored probabilities.
        string? name = pair.Material1?.Info.Name?.TrimStart(',');
        if (string.IsNullOrEmpty(name)) return new FxVisualNode(null, null, null);
        _materials.Add(name);
        return new FxVisualNode(name, null, null);
    }

    internal FxPreviewVertex[] Project(in FxParticleSample sample, MaterialSurfaceTypeBits required)
    {
        float radius = sample.Size.X;
        if (!float.IsFinite(radius) || radius < 0.1f) return [];
        Vector3 normal = Vector3.TransformNormal(Vector3.UnitX, sample.Orientation);
        (float sin, float cos) = MathF.SinCos(sample.Rotation);
        Vector3 v = Vector3.TransformNormal(new Vector3(0, cos, sin), sample.Orientation);
        Vector3 u = Vector3.Cross(normal, v);
        Vector3 extent = (Vector3.Abs(normal) + Vector3.Abs(u) + Vector3.Abs(v)) * radius;
        Vector3 min = sample.Center - extent, max = sample.Center + extent;
        var output = new List<FxPreviewVertex>();
        foreach (var (batch, range, bounds, types, page) in _receivers)
        {
            if ((types & required) != required ||
                !Vector3.LessThanOrEqualAll(bounds.Min, max) ||
                !Vector3.GreaterThanOrEqualAll(bounds.Max, min)) continue;
            int end = range.FirstIndex + range.IndexCount;
            for (int i = range.FirstIndex; i < end; i += 3)
            {
                var a = FxMarkPoint.Read(batch, i, sample.Center);
                var b = FxMarkPoint.Read(batch, i + 1, sample.Center);
                var c = FxMarkPoint.Read(batch, i + 2, sample.Center);
                // Clockwise triangles must face the projection direction within 60 degrees.
                Vector3 face = Vector3.Cross(a.Offset - b.Offset, c.Offset - b.Offset);
                float dot = Vector3.Dot(face, normal);
                if (dot <= 0 || dot * dot < face.LengthSquared() * 0.25f) continue;
                AddFragments(output, page, sample.Center, a, b, c, normal, u, v, radius, Vector3.Normalize(face));
                if (output.Count == MaximumVertices) return output.ToArray();
            }
        }
        return output.ToArray();
    }

    private static void AddFragments(List<FxPreviewVertex> output, byte page, Vector3 center,
        FxMarkPoint a, FxMarkPoint b, FxMarkPoint c, Vector3 normal, Vector3 u, Vector3 v, float radius, Vector3 face)
    {
        // Clipping a triangle against the six planes of the oriented mark volume adds at most six vertices.
        Span<FxMarkPoint> polygon = stackalloc FxMarkPoint[9];
        Span<FxMarkPoint> scratch = stackalloc FxMarkPoint[9];
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        int count = 3;
        ReadOnlySpan<Vector3> axes = [normal, u, v];
        foreach (Vector3 axis in axes)
        {
            count = Clip(polygon[..count], scratch, axis, radius);
            if (count < 3) return;
            count = Clip(scratch[..count], polygon, -axis, radius);
            if (count < 3) return;
        }

        FxPreviewVertex Vertex(FxMarkPoint point)
        {
            Vector3 delta = point.Offset;
            Vector2 uv = new Vector2(Vector3.Dot(delta, u), Vector3.Dot(delta, v)) * (0.5f / radius) + new Vector2(0.5f);
            // Leave depth bias to the authored mark pass.
            return new FxPreviewVertex(center + delta, face, uv, Vector4.One,
                u, hasTangent: true, positionW: -1) { LightmapIndex = page, LightmapUv = point.LightmapUv };
        }

        var first = Vertex(polygon[0]);
        for (int i = 2; i < count && output.Count < MaximumVertices; i++)
        {
            output.Add(first);
            output.Add(Vertex(polygon[i - 1]));
            output.Add(Vertex(polygon[i]));
        }
    }

    private static int Clip(ReadOnlySpan<FxMarkPoint> input, Span<FxMarkPoint> output, Vector3 axis, float radius)
    {
        int count = 0;
        FxMarkPoint previous = input[^1];
        float from = radius - Vector3.Dot(previous.Offset, axis);
        foreach (FxMarkPoint current in input)
        {
            float to = radius - Vector3.Dot(current.Offset, axis);
            if ((from < 0 && to > 0) || (from > 0 && to < 0))
                output[count++] = FxMarkPoint.Lerp(previous, current, from / (from - to));
            if (to >= 0) output[count++] = current;
            previous = current;
            from = to;
        }
        return count;
    }
}
