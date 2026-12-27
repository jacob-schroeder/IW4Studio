using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Render.EditorPreview;
using IW4.Studio.Desktop.Editors.XAnim;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.Weapon;

internal static class WeaponAnimationAssembly
{
    internal static bool TryResolve(FastFileWorkspace workspace, WeaponDef definition, bool includeKnife,
        out IReadOnlyList<XAnimPreviewModelComponent> components, out string? reason,
        XModelAsset? fallbackHands = null)
    {
        components = [];
        XModelAsset? Resolve(XModelAsset? reference) =>
            !string.IsNullOrWhiteSpace(reference?.Name) &&
            XAnimModelPreview.TryResolveModel(workspace, reference.Name, out var model, out _)
                ? model : null;

        if ((Resolve(definition.HandModel) ?? fallbackHands) is not { } hands)
        {
            reason = "The first-person hand/arms model is unresolved.";
            return false;
        }
        if (Resolve(definition.GunModels.FirstOrDefault()) is not { } gun)
        {
            reason = "View model index 0 is empty or unresolved.";
            return false;
        }
        XModelAsset? rocket = Resolve(definition.RocketModel);
        if (definition.RocketModel is not null && rocket is null)
        {
            reason = "Rocket model is present but unresolved.";
            return false;
        }
        XModelAsset? knife = includeKnife ? Resolve(definition.KnifeModel) : null;
        if (includeKnife && definition.KnifeModel is not null && knife is null)
        {
            reason = "Knife model is present but unresolved.";
            return false;
        }
        components = Components(hands, gun, rocket, knife);
        reason = null;
        return true;
    }

    internal static IReadOnlyList<XAnimPreviewModelComponent> Components(
        XModelAsset hands,
        XModelAsset viewModel,
        XModelAsset? rocket,
        XModelAsset? knife)
    {
        var components = new List<XAnimPreviewModelComponent>
        {
            new(hands),
            new(viewModel, "tag_weapon")
        };
        if (rocket is not null)
            components.Add(new XAnimPreviewModelComponent(rocket, "tag_clip"));
        if (knife is not null)
            components.Add(new XAnimPreviewModelComponent(knife, "tag_knife_attach"));
        return components;
    }
}
