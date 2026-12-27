using System.Numerics;

namespace IW4.Render.SceneBuilding;

internal readonly record struct MapFxScriptPlacement(MapFxScriptKind Kind, int Index)
{
    internal bool IsLoopSound => Kind == MapFxScriptKind.LoopSound;
    internal string? EffectId { get; init; }
    internal string? SoundAlias { get; init; }
    internal string? Exploder { get; init; }
    internal string? Flag { get; init; }
    internal Vector3? Origin { get; init; }
    internal Vector3? Angles { get; init; }
    internal float? DelaySeconds { get; init; } = MapFxScriptReader.DefaultDelaySeconds;
}
