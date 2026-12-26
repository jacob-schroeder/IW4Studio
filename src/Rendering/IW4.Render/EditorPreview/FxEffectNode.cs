using IW4.Game.Assets.Fx;

namespace IW4.Render.EditorPreview;

internal sealed record FxEffectNode(IReadOnlyList<FxElementNode> Elements,
    double DurationMilliseconds, double LoopingLifeMilliseconds)
{
    internal bool NeedsCollision => Elements.Any(node => node.Definition.Flags.UsesCollision ||
        node.Definition.Flags.UsesModelPhysics ||
        (node.Definition.ElemType == FxElemType.SparkFountain && !node.Definition.Flags.FountainDisablesCollision) ||
        node.Children.Any(child => child.NeedsCollision));

    internal bool HasLights => Elements.Any(node =>
        node.Definition.ElemType is FxElemType.OmniLight or FxElemType.SpotLight ||
        node.Children.Any(child => child.HasLights));

    internal bool HasSounds { get; } = Elements.Any(node =>
        node.Visuals.Any(visual => visual.SoundName is not null) ||
        node.Children.Any(child => child.HasSounds));

    internal IEnumerable<string> Materials
    {
        get
        {
            foreach (FxElementNode element in Elements)
            {
                foreach (FxVisualNode visual in element.Visuals)
                {
                    if (visual.Material is { } material) yield return material;
                    if (visual.Model is { } model)
                        foreach (var batch in model) yield return batch.Material;
                }
                foreach (FxEffectNode child in element.Children)
                    foreach (string material in child.Materials) yield return material;
            }
        }
    }
}
