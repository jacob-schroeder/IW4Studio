using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed class SceneDrawOrder
{
    private readonly List<SceneDraw> _opaque = [];
    private readonly List<SceneDraw> _water = [];
    private readonly List<SceneDraw> _lines = [];
    private readonly List<SceneDraw> _batches = [];
    private readonly List<(int Batch, int Start, Vector3 Center)> _transparent = [];
    private readonly List<(int Index, int SortKey, float Distance)> _distances = [];
    private readonly List<SceneDraw> _ordered = [];
    private Vector3? _eye;

    internal void Clear()
    {
        _eye = null;
        _opaque.Clear();
        _water.Clear();
        _lines.Clear();
        _batches.Clear();
        _transparent.Clear();
        _distances.Clear();
        _ordered.Clear();
    }

    internal void Add(SceneDraw draw, bool lines, MaterialSurfaceState surface,
        ReadOnlySpan<SceneVertex> vertices, int baseVertex = 0)
    {
        if (lines) _lines.Add(draw);
        else if (draw.Water) _water.Add(draw);
        else if (!surface.IsBlended) _opaque.Add(draw);
        else
        {
            int batch = _batches.Count;
            _batches.Add(draw);
            for (int index = draw.Start; index < draw.Start + draw.Count; index += 3)
            {
                Vector3 center = SceneVertex.TriangleCenter(vertices, index - baseVertex);
                _transparent.Add((batch, index, center));
            }
        }
    }

    internal IReadOnlyList<SceneDraw> ForCamera(Vector3 eye,
        IReadOnlyDictionary<MapEntity, Matrix4x4>? poses, bool posesChanged)
    {
        if (_eye.HasValue && (_transparent.Count == 0 || (!posesChanged && _eye.Value == eye))) return _ordered;
        _eye = eye;
        _ordered.Clear();
        _ordered.AddRange(_opaque);
        _distances.Clear();
        for (int i = 0; i < _transparent.Count; i++)
        {
            var (batch, _, center) = _transparent[i];
            var draw = _batches[batch];
            if (draw.Owner is { } owner && poses?.TryGetValue(owner, out var pose) == true)
                center = Vector3.Transform(center, pose);
            _distances.Add((i, draw.SortKey, Vector3.DistanceSquared(eye, center)));
        }
        _distances.Sort(static (a, b) =>
        {
            int order = a.SortKey.CompareTo(b.SortKey);
            if (order != 0) return order;
            int distance = b.Distance.CompareTo(a.Distance);
            return distance != 0 ? distance : a.Index.CompareTo(b.Index);
        });
        bool waterPending = _water.Count > 0;
        foreach (var (index, key, _) in _distances)
        {
            if (waterPending && key >= (int)WaterMaterialAuthoring.SurfaceSortKey)
            {
                _ordered.AddRange(_water);
                waterPending = false;
            }
            var (batch, start, _) = _transparent[index];
            var draw = _batches[batch];
            if (_ordered.Count > 0)
            {
                var previous = _ordered[^1];
                if (previous.Constants == draw.Constants && previous.Start + previous.Count == start)
                {
                    _ordered[^1] = previous with { Count = previous.Count + 3 };
                    continue;
                }
            }
            _ordered.Add(draw with { Start = start, Count = 3 });
        }
        if (waterPending) _ordered.AddRange(_water);
        _ordered.AddRange(_lines);
        return _ordered;
    }
}
