using IW4.Render.Transforms;
using System.Numerics;

namespace IW4.Render.UI;

/// <summary>
/// One packet-native UI vertex. The proven trivial_vertcol_simple2d contract
/// consumes position at RSX input 0, color at input 3, and UV at input 8.
/// Fragment tint semantics are texture RGBA multiplied by vertex RGBA.
/// </summary>
public readonly record struct UiMaterialVertex(
    Vector4 Position,
    Vector2 TextureCoordinate,
    Vector4 Color)
{
    public bool IsFinite =>
        RenderNumerics.IsFinite(Position) &&
        RenderNumerics.IsFinite(TextureCoordinate) &&
        RenderNumerics.IsFinite(Color);
}
