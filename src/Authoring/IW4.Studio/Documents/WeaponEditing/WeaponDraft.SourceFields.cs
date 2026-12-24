using IW4.Game.Assets.Weapon;

namespace IW4.Studio.Documents;

public sealed partial class WeaponDraft
{
    public void SetDefinitionOverlayDescription(string? value) =>
        SetDefinitionValues(WeaponGraph.Copy(RequireDefinition(), value));

    public void SetDefinitionAimMovementTuningAimPadding(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AimPadding), value);
}
