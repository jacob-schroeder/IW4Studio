using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed class SceneUnderwater
{
    private readonly List<(MapBrush Brush, Vector3 Color)> _volumes = [];
    private bool _inside;
    private Vector3 _color;
    private float _opacity;
    private double _lastTime;

    internal void SetVolumes(IEnumerable<MapBrush> brushes, Func<string, MaterialSource?> resolve)
    {
        _volumes.Clear();
        foreach (var brush in brushes)
        {
            if (brush.Faces.Count == 0 || !brush.Faces.All(face => resolve(face.Material)?.IsWater == true))
                continue;
            var top = brush.Faces.OrderByDescending(face => face.Normal.Z)
                .ThenBy(face => face.Material, StringComparer.Ordinal).First();
            if (resolve(top.Material) is { } source)
            {
                var water = source.WaterColor;
                _volumes.Add((brush, new Vector3(water.X, water.Y, water.Z)));
            }
        }
        if (_volumes.Count == 0)
        {
            _inside = false;
            _opacity = 0;
        }
    }

    internal Vector4 Update(Vector3 eye, double seconds)
    {
        float margin = (_inside ? 1 : -1) * WaterMaterialAuthoring.UnderwaterBoundaryInset;
        _inside = false;
        foreach (var (brush, color) in _volumes)
        {
            if (!Contains(brush, eye, margin))
                continue;
            _color = color;
            _inside = true;
            break;
        }
        float step = (float)Math.Clamp(seconds - _lastTime, 0, 0.1) / WaterMaterialAuthoring.UnderwaterFadeSeconds;
        _lastTime = seconds;
        _opacity = Math.Clamp(_opacity + (_inside ? step : -step), 0, 1);
        return new Vector4(_color, _opacity * WaterMaterialAuthoring.UnderwaterOpacity);
    }

    private static bool Contains(MapBrush brush, Vector3 eye, float margin)
    {
        foreach (var face in brush.Faces)
        {
            if (BrushGeometry.Dot(eye - face.A, face.Normal) > margin)
                return false;
        }
        return true;
    }
}
