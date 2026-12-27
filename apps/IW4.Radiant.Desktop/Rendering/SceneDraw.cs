using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Rendering;

internal readonly record struct SceneDraw(string Material, int Start, int Count, bool Lines, bool Sky, bool Water, bool Reflect, int SortKey,
    int LightmapIndex, byte PrimaryLightIndex, byte ReflectionProbeIndex,
    MapEntity? Owner,
    nint Pipeline, nint Frame, nint Constants, nint SunConstants, nint LocalConstants)
{
    internal bool IsEffect { get; init; }
    internal bool CastsShadow => SunConstants != 0;
}
