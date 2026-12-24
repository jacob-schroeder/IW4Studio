using System.Numerics;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Rendering;

internal readonly record struct FogPreview(bool Enabled, Vector3 Color, float StartDistance, float HalfDistance,
    float MaxOpacity = 1)
{
    internal static FogPreview Disabled => new(false, MapFogProperties.Default.Color,
        MapFogProperties.Default.StartDistance, MapFogProperties.Default.HalfDistance, MapFogProperties.Default.MaxOpacity);
}
