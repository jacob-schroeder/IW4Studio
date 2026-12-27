using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.MapSource;
using IW4.Render;
using IW4.Render.Visibility;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed class SceneDrawOrder
{
    private readonly List<(SceneDraw Draw, RenderBounds Bounds)> _opaque = [];
    private readonly List<SceneDraw> _water = [];
    private readonly List<SceneDraw> _lines = [];
    private readonly List<SceneDraw> _batches = [];
    private readonly List<(int Batch, int Start, Vector3 Center, RenderBounds Bounds)> _transparent = [];
    private readonly List<(int Index, int SortKey, float Distance)> _distances = [];
    private readonly List<SceneDraw> _visibleOpaque = [];
    private readonly List<SceneDraw> _ordered = [];
    private Matrix4x4? _viewProjection;
    private bool _includesEffects;

    internal void Clear()
    {
        _viewProjection = null;
        _opaque.Clear();
        _water.Clear();
        _lines.Clear();
        _batches.Clear();
        _transparent.Clear();
        _distances.Clear();
        _visibleOpaque.Clear();
        _ordered.Clear();
    }

    internal void Add(SceneDraw draw, MaterialSurfaceState surface,
        ReadOnlySpan<SceneVertex> vertices, int baseVertex = 0)
    {
        if (draw.Lines) _lines.Add(draw);
        else if (draw.Water) _water.Add(draw);
        else if (!surface.IsBlended) AddOpaque(draw, vertices, baseVertex);
        else
        {
            int batch = _batches.Count;
            _batches.Add(draw);
            for (int index = draw.Start; index < draw.Start + draw.Count; index += 3)
            {
                int offset = index - baseVertex;
                Vector3 center = SceneVertex.TriangleCenter(vertices, offset);
                _transparent.Add((batch, index, center, Bounds(vertices.Slice(offset, 3))));
            }
        }
    }

    private void AddOpaque(SceneDraw draw, ReadOnlySpan<SceneVertex> vertices, int baseVertex)
    {
        // Materials can span the whole map. Bound consecutive triangles without
        // changing their order or duplicating the GPU resources for each range.
        if (draw.Owner is not null || draw.Sky)
        {
            _opaque.Add((draw, RenderBounds.Empty));
            return;
        }
        const int verticesPerRange = 256 * 3;
        int end = draw.Start + draw.Count;
        for (int start = draw.Start; start < end; start += verticesPerRange)
        {
            int count = Math.Min(end - start, verticesPerRange);
            _opaque.Add((draw with { Start = start, Count = count }, Bounds(vertices.Slice(start - baseVertex, count))));
        }
    }

    private static RenderBounds Bounds(ReadOnlySpan<SceneVertex> vertices)
    {
        var bounds = RenderBounds.Empty;
        foreach (ref readonly var vertex in vertices) bounds = bounds.Include(vertex.Position);
        return bounds;
    }

    internal IReadOnlyList<SceneDraw> ForCamera(Vector3 eye, Matrix4x4 viewProjection,
        IReadOnlyDictionary<MapEntity, Matrix4x4>? poses, bool posesChanged, SceneDrawOrder? effects)
    {
        if (posesChanged || _viewProjection != viewProjection)
            SortVisible(eye, viewProjection, poses);
        else if (effects is null && !_includesEffects) return _ordered;

        _includesEffects = effects is not null;
        _ordered.Clear();
        _ordered.AddRange(_visibleOpaque);
        if (effects is not null)
        {
            effects.SortVisible(eye, viewProjection, null);
            _ordered.AddRange(effects._visibleOpaque);
        }
        // Only the FX stream changes when the camera is still. Merge it into
        // the cached world order so glass, water and sprites composite together.
        int worldIndex = 0, effectIndex = 0;
        bool waterPending = _water.Count > 0;
        while (worldIndex < _distances.Count || effects is not null && effectIndex < effects._distances.Count)
        {
            SceneDrawOrder source;
            int cursor;
            if (effects is not null && effectIndex < effects._distances.Count &&
                (worldIndex == _distances.Count || CompareDepth(effects._distances[effectIndex], _distances[worldIndex]) < 0))
            {
                source = effects;
                cursor = effectIndex++;
            }
            else
            {
                source = this;
                cursor = worldIndex++;
            }
            var (index, key, _) = source._distances[cursor];
            if (waterPending && key >= (int)WaterMaterialAuthoring.SurfaceSortKey)
            {
                _ordered.AddRange(_water);
                waterPending = false;
            }
            var (batch, start, _, _) = source._transparent[index];
            AppendRange(_ordered, source._batches[batch], start, 3);
        }
        if (waterPending) _ordered.AddRange(_water);
        _ordered.AddRange(_lines);
        return _ordered;
    }

    private void SortVisible(Vector3 eye, Matrix4x4 viewProjection, IReadOnlyDictionary<MapEntity, Matrix4x4>? poses)
    {
        _viewProjection = viewProjection;
        Span<Vector4> planes = stackalloc Vector4[MapRenderCameraFrustum.PlaneCount];
        // Close inspection can round the far plane to infinity.
        bool cull = viewProjection.M14 != viewProjection.M13 || viewProjection.M24 != viewProjection.M23 ||
            viewProjection.M34 != viewProjection.M33;
        if (cull) MapRenderCameraFrustum.BuildPlanes(viewProjection, planes);
        _visibleOpaque.Clear();
        foreach (var (draw, bounds) in _opaque)
            if (!cull || MapRenderCameraFrustum.Intersects(bounds, planes))
                AppendRange(_visibleOpaque, draw, draw.Start, draw.Count);
        _distances.Clear();
        for (int i = 0; i < _transparent.Count; i++)
        {
            var (batch, _, center, bounds) = _transparent[i];
            var draw = _batches[batch];
            if (draw.Owner is { } owner && poses?.TryGetValue(owner, out var pose) == true)
                center = Vector3.Transform(center, pose);
            else if (cull && !MapRenderCameraFrustum.Intersects(bounds, planes)) continue;
            _distances.Add((i, draw.SortKey, Vector3.DistanceSquared(eye, center)));
        }
        _distances.Sort(static (a, b) =>
        {
            int order = CompareDepth(a, b);
            return order != 0 ? order : a.Index.CompareTo(b.Index);
        });
    }

    private static int CompareDepth((int Index, int SortKey, float Distance) a, (int Index, int SortKey, float Distance) b)
    {
        int order = a.SortKey.CompareTo(b.SortKey);
        return order != 0 ? order : b.Distance.CompareTo(a.Distance);
    }

    private static void AppendRange(List<SceneDraw> draws, in SceneDraw draw, int start, int count)
    {
        if (draws.Count > 0 && draws[^1] is var previous &&
            previous.Constants == draw.Constants && previous.Start + previous.Count == start)
            draws[^1] = previous with { Count = previous.Count + count };
        else
            draws.Add(draw with { Start = start, Count = count });
    }
}
