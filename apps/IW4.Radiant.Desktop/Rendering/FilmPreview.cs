using System.Numerics;

namespace IW4.Radiant.Desktop.Rendering;

internal readonly record struct FilmPreview(float Brightness, float Contrast, float Desaturation,
    Vector3 LightTint, Vector3 DarkTint)
{
    internal static FilmPreview Neutral => new(0, 1, 0, Vector3.One, Vector3.One);
    internal bool IsNeutral => this == Neutral;
}
