using System.Numerics;

namespace IW4.Render.SceneBuilding;

internal readonly record struct MapFxScriptPlacement(bool IsLoopSound, int Index)
{
    internal string? EffectId { get; init; }
    internal string? SoundAlias { get; init; }
    internal Vector3? Origin { get; init; }
    internal Vector3? Angles { get; init; }
    internal float? DelaySeconds { get; init; } = MapFxScriptReader.DefaultDelaySeconds;
}
