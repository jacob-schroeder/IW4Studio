using IW4.Game.Math;

namespace IW4.Formats.Codecs.D3dbsp;

internal readonly record struct D3dbspModelPlacement(
    string ModelName,
    Vec3 Origin,
    Vec3 Angles,
    IReadOnlyList<Vec3> Axis,
    float Scale);
