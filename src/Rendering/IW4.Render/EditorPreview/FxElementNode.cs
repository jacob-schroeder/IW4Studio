using IW4.Game.Assets.Fx;

namespace IW4.Render.EditorPreview;

internal sealed record FxElementNode(int Index, FxElemDef Definition, bool Looping,
    IReadOnlyList<FxVisualNode> Visuals, FxTrailDef? Trail, FxEffectNode? Impact,
    FxEffectNode? Death, FxEffectNode? Emission, FxMarkWorld? MarkWorld = null)
{
    internal IEnumerable<FxEffectNode> Children
    {
        get
        {
            foreach (FxVisualNode visual in Visuals)
                if (visual.Child is { } child) yield return child;
            if (Impact is not null) yield return Impact;
            if (Death is not null) yield return Death;
            if (Emission is not null) yield return Emission;
        }
    }
}
