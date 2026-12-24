using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Game.ScriptStrings;
using FxEffectDefAsset = IW4.Game.Assets.Fx.FxEffectDefAsset;
using Vec2 = IW4.Game.Math.Vec2;
using Vec3 = IW4.Game.Math.Vec3;

namespace IW4.Studio.Documents;

public sealed partial class WeaponDraft
{
    // Only copy the edited path. The value setters validate the edit and reconcile pointer provenance.
    private static T CopyWith<T>(T source, string name, object? value) where T : class, new()
    {
        var copy = WeaponGraph.CopyFields(source);
        WeaponProperties<T>.All[name].SetValue(copy, value);
        return copy;
    }

    private static IReadOnlyList<T> ReplaceItem<T>(IReadOnlyList<T> source, int index, T value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (index >= source.Count) throw new ArgumentOutOfRangeException(nameof(index));
        var result = source.ToArray();
        result[index] = value;
        return Array.AsReadOnly(result);
    }

    private void SetVariantField(string name, object? value) =>
        SetVariantValues(CopyWith(Variant, name, value));

    public void SetVariantDisplayName(string? value) =>
        SetVariantField(nameof(WeaponVariantDef.DisplayName), value);

    public void SetVariantHideTags(int index, ScriptStringReference value) =>
        SetVariantField(nameof(WeaponVariantDef.HideTags),
            ReplaceItem(Variant.HideTags, index, value));

    public void SetVariantAnimationNames(int index, string? value) =>
        SetVariantField(nameof(WeaponVariantDef.AnimationNames),
            ReplaceItem(Variant.AnimationNames, index, value));

    public void SetVariantAdsZoomFov(float value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsZoomFov), value);

    public void SetVariantAdsTransitionInTime(int value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsTransitionInTime), value);

    public void SetVariantAdsTransitionOutTime(int value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsTransitionOutTime), value);

    public void SetVariantClipSize(int value) =>
        SetVariantField(nameof(WeaponVariantDef.ClipSize), value);

    public void SetVariantImpactType(WeaponImpactType value) =>
        SetVariantField(nameof(WeaponVariantDef.ImpactType), value);

    public void SetVariantFireTime(int value) =>
        SetVariantField(nameof(WeaponVariantDef.FireTime), value);

    public void SetVariantDpadIconRatio(WeaponIconRatio value) =>
        SetVariantField(nameof(WeaponVariantDef.DpadIconRatio), value);

    public void SetVariantPenetrateMultiplier(float value) =>
        SetVariantField(nameof(WeaponVariantDef.PenetrateMultiplier), value);

    public void SetVariantAdsViewKickCenterSpeed(float value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsViewKickCenterSpeed), value);

    public void SetVariantHipViewKickCenterSpeed(float value) =>
        SetVariantField(nameof(WeaponVariantDef.HipViewKickCenterSpeed), value);

    public void SetVariantAlternateWeaponName(string? value) =>
        SetVariantField(nameof(WeaponVariantDef.AlternateWeaponName), value);

    public void SetVariantAlternateWeaponIndex(uint value) =>
        SetVariantField(nameof(WeaponVariantDef.AlternateWeaponIndex), value);

    public void SetVariantAlternateRaiseTime(int value) =>
        SetVariantField(nameof(WeaponVariantDef.AlternateRaiseTime), value);

    public void SetVariantKillIcon(MaterialAsset? value) =>
        SetVariantField(nameof(WeaponVariantDef.KillIcon), value);

    public void SetVariantDpadIcon(MaterialAsset? value) =>
        SetVariantField(nameof(WeaponVariantDef.DpadIcon), value);

    public void SetVariantFireAnimLength(int value) =>
        SetVariantField(nameof(WeaponVariantDef.FireAnimLength), value);

    public void SetVariantFirstRaiseTime(int value) =>
        SetVariantField(nameof(WeaponVariantDef.FirstRaiseTime), value);

    public void SetVariantAmmoDropStockMax(int value) =>
        SetVariantField(nameof(WeaponVariantDef.AmmoDropStockMax), value);

    public void SetVariantAdsDofStart(float value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsDofStart), value);

    public void SetVariantAdsDofEnd(float value) =>
        SetVariantField(nameof(WeaponVariantDef.AdsDofEnd), value);

    public void SetVariantAiVsAiAccuracyGraphKnots(int index, Vec2 value) =>
        SetVariantField(nameof(WeaponVariantDef.AiVsAiAccuracyGraphKnots),
            ReplaceItem(Variant.AiVsAiAccuracyGraphKnots, index, value));

    public void SetVariantAiVsPlayerAccuracyGraphKnots(int index, Vec2 value) =>
        SetVariantField(nameof(WeaponVariantDef.AiVsPlayerAccuracyGraphKnots),
            ReplaceItem(Variant.AiVsPlayerAccuracyGraphKnots, index, value));

    public void SetVariantMotionTracker(byte value) =>
        SetVariantField(nameof(WeaponVariantDef.MotionTracker), value);

    public void SetVariantEnhanced(byte value) =>
        SetVariantField(nameof(WeaponVariantDef.Enhanced), value);

    public void SetVariantDpadIconShowsAmmo(byte value) =>
        SetVariantField(nameof(WeaponVariantDef.DpadIconShowsAmmo), value);

    private void SetDefinitionField(string name, object? value) =>
        SetDefinitionValues(CopyWith(RequireDefinition(), name, value));

    public void SetDefinitionGunModels(int index, XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.GunModels),
            ReplaceItem(RequireDefinition().GunModels, index, value));

    public void SetDefinitionHandModel(XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.HandModel), value);

    public void SetDefinitionRightHandAnimationNames(int index, string? value) =>
        SetDefinitionField(nameof(WeaponDef.RightHandAnimationNames),
            ReplaceItem(RequireDefinition().RightHandAnimationNames, index, value));

    public void SetDefinitionLeftHandAnimationNames(int index, string? value) =>
        SetDefinitionField(nameof(WeaponDef.LeftHandAnimationNames),
            ReplaceItem(RequireDefinition().LeftHandAnimationNames, index, value));

    public void SetDefinitionModeName(string? value) =>
        SetDefinitionField(nameof(WeaponDef.ModeName), value);

    public void SetDefinitionPlayerAnimType(int value) =>
        SetDefinitionField(nameof(WeaponDef.PlayerAnimType), value);

    public void SetDefinitionWeaponType(WeaponType value) =>
        SetDefinitionField(nameof(WeaponDef.WeaponType), value);

    public void SetDefinitionWeaponClass(WeaponClass value) =>
        SetDefinitionField(nameof(WeaponDef.WeaponClass), value);

    public void SetDefinitionPenetrateType(PenetrateType value) =>
        SetDefinitionField(nameof(WeaponDef.PenetrateType), value);

    public void SetDefinitionInventoryType(WeaponInventoryType value) =>
        SetDefinitionField(nameof(WeaponDef.InventoryType), value);

    public void SetDefinitionFireType(WeaponFireType value) =>
        SetDefinitionField(nameof(WeaponDef.FireType), value);

    public void SetDefinitionOffhandClass(OffhandClass value) =>
        SetDefinitionField(nameof(WeaponDef.OffhandClass), value);

    public void SetDefinitionStance(WeaponStance value) =>
        SetDefinitionField(nameof(WeaponDef.Stance), value);

    public void SetDefinitionBounceSounds(int index, WeaponSoundAliasField value) =>
        SetDefinitionField(nameof(WeaponDef.BounceSounds),
            ReplaceItem(RequireDefinition().BounceSounds, index, value));

    public void SetDefinitionWorldGunModels(int index, XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.WorldGunModels),
            ReplaceItem(RequireDefinition().WorldGunModels, index, value));

    public void SetDefinitionWorldClipModel(XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.WorldClipModel), value);

    public void SetDefinitionRocketModel(XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.RocketModel), value);

    public void SetDefinitionKnifeModel(XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.KnifeModel), value);

    public void SetDefinitionWorldKnifeModel(XModelAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.WorldKnifeModel), value);

    public void SetDefinitionPhysCollmap(PhysCollmapAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.PhysCollmap), value);

    public void SetDefinitionPhysCollmapName(string? value) =>
        SetDefinitionField(nameof(WeaponDef.PhysCollmapName), value);

    public void SetDefinitionScriptName(string? value) =>
        SetDefinitionField(nameof(WeaponDef.ScriptName), value);

    public void SetDefinitionAdsTransitionInRate(float value) =>
        SetDefinitionField(nameof(WeaponDef.AdsTransitionInRate), value);

    public void SetDefinitionAdsTransitionOutRate(float value) =>
        SetDefinitionField(nameof(WeaponDef.AdsTransitionOutRate), value);

    public void SetDefinitionMinDamage(int value) =>
        SetDefinitionField(nameof(WeaponDef.MinDamage), value);

    public void SetDefinitionMinPlayerDamage(int value) =>
        SetDefinitionField(nameof(WeaponDef.MinPlayerDamage), value);

    public void SetDefinitionMaxDamageRange(float value) =>
        SetDefinitionField(nameof(WeaponDef.MaxDamageRange), value);

    public void SetDefinitionMinDamageRange(float value) =>
        SetDefinitionField(nameof(WeaponDef.MinDamageRange), value);

    public void SetDefinitionDestabilizationRateTime(float value) =>
        SetDefinitionField(nameof(WeaponDef.DestabilizationRateTime), value);

    public void SetDefinitionDestabilizationCurvatureMax(float value) =>
        SetDefinitionField(nameof(WeaponDef.DestabilizationCurvatureMax), value);

    public void SetDefinitionDestabilizeDistance(int value) =>
        SetDefinitionField(nameof(WeaponDef.DestabilizeDistance), value);

    public void SetDefinitionLocationDamageMultipliers(int index, float value) =>
        SetDefinitionField(nameof(WeaponDef.LocationDamageMultipliers),
            ReplaceItem(RequireDefinition().LocationDamageMultipliers, index, value));

    public void SetDefinitionTracer(TracerDefAsset? value) =>
        SetDefinitionField(nameof(WeaponDef.Tracer), value);

    public void SetDefinitionTurretScopeZoomRate(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretScopeZoomRate), value);

    public void SetDefinitionTurretScopeZoomMin(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretScopeZoomMin), value);

    public void SetDefinitionTurretScopeZoomMax(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretScopeZoomMax), value);

    public void SetDefinitionTurretOverheatUpRate(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretOverheatUpRate), value);

    public void SetDefinitionTurretOverheatDownRate(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretOverheatDownRate), value);

    public void SetDefinitionTurretOverheatPenalty(float value) =>
        SetDefinitionField(nameof(WeaponDef.TurretOverheatPenalty), value);

    private void SetNoteTrackMapsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.NoteTrackMaps), CopyWith(RequireDefinition().NoteTrackMaps, name, value));

    public void SetDefinitionNoteTrackMapsSoundMappings(int index, WeaponNoteTrackMapEntry value) =>
        SetNoteTrackMapsField(nameof(WeaponNoteTrackMaps.SoundMappings),
            ReplaceItem(RequireDefinition().NoteTrackMaps.SoundMappings, index, value));

    public void SetDefinitionNoteTrackMapsRumbleMappings(int index, WeaponNoteTrackMapEntry value) =>
        SetNoteTrackMapsField(nameof(WeaponNoteTrackMaps.RumbleMappings),
            ReplaceItem(RequireDefinition().NoteTrackMaps.RumbleMappings, index, value));

    private void SetFlashEffectsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.FlashEffects), CopyWith(RequireDefinition().FlashEffects, name, value));

    public void SetDefinitionFlashEffectsView(FxEffectDefAsset? value) =>
        SetFlashEffectsField(nameof(WeaponFlashEffectFields.View), value);

    public void SetDefinitionFlashEffectsWorld(FxEffectDefAsset? value) =>
        SetFlashEffectsField(nameof(WeaponFlashEffectFields.World), value);

    public void SetPrimarySoundName(WeaponPrimarySoundSlot slot, string? value)
    {
        var sounds = RequireDefinition().PrimarySounds;
        var sound = sounds.Get(slot) ?? throw new InvalidOperationException($"Missing weapon sound field '{slot}'.");
        var replacement = CopyWith(sound, nameof(WeaponSoundAliasField.Name), value);
        SetDefinitionField(nameof(WeaponDef.PrimarySounds), CopyWith(sounds, slot.ToString(), replacement));
    }

    private void SetShellEjectEffectsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.ShellEjectEffects),
            CopyWith(RequireDefinition().ShellEjectEffects, name, value));

    public void SetDefinitionShellEjectEffectsView(FxEffectDefAsset? value) =>
        SetShellEjectEffectsField(nameof(WeaponShellEjectEffectFields.View), value);

    public void SetDefinitionShellEjectEffectsWorld(FxEffectDefAsset? value) =>
        SetShellEjectEffectsField(nameof(WeaponShellEjectEffectFields.World), value);

    public void SetDefinitionShellEjectEffectsViewLastShot(FxEffectDefAsset? value) =>
        SetShellEjectEffectsField(nameof(WeaponShellEjectEffectFields.ViewLastShot), value);

    public void SetDefinitionShellEjectEffectsWorldLastShot(FxEffectDefAsset? value) =>
        SetShellEjectEffectsField(nameof(WeaponShellEjectEffectFields.WorldLastShot), value);

    private void SetReticleField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Reticle), CopyWith(RequireDefinition().Reticle, name, value));

    public void SetDefinitionReticleCenterMaterial(MaterialAsset? value) =>
        SetReticleField(nameof(WeaponReticleFields.CenterMaterial), value);

    public void SetDefinitionReticleSideMaterial(MaterialAsset? value) =>
        SetReticleField(nameof(WeaponReticleFields.SideMaterial), value);

    public void SetDefinitionReticleCenterSize(int value) =>
        SetReticleField(nameof(WeaponReticleFields.CenterSize), value);

    public void SetDefinitionReticleSideSize(int value) =>
        SetReticleField(nameof(WeaponReticleFields.SideSize), value);

    public void SetDefinitionReticleMinOffset(int value) =>
        SetReticleField(nameof(WeaponReticleFields.MinOffset), value);

    public void SetDefinitionReticleActiveType(ActiveReticleType value) =>
        SetReticleField(nameof(WeaponReticleFields.ActiveType), value);

    private void SetViewMovementField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.ViewMovement), CopyWith(RequireDefinition().ViewMovement, name, value));

    public void SetDefinitionViewMovementStandMove(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.StandMove), value);

    public void SetDefinitionViewMovementStandRotation(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.StandRotation), value);

    public void SetDefinitionViewMovementStrafeMove(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.StrafeMove), value);

    public void SetDefinitionViewMovementStrafeRotation(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.StrafeRotation), value);

    public void SetDefinitionViewMovementDuckedOffset(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.DuckedOffset), value);

    public void SetDefinitionViewMovementDuckedMove(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.DuckedMove), value);

    public void SetDefinitionViewMovementDuckedRotation(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.DuckedRotation), value);

    public void SetDefinitionViewMovementProneOffset(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.ProneOffset), value);

    public void SetDefinitionViewMovementProneMove(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.ProneMove), value);

    public void SetDefinitionViewMovementProneRotation(Vec3 value) =>
        SetViewMovementField(nameof(WeaponViewMovementFields.ProneRotation), value);

    private void SetPositionalMovementField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.PositionalMovement),
            CopyWith(RequireDefinition().PositionalMovement, name, value));

    public void SetDefinitionPositionalMovementPositionMoveRate(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.PositionMoveRate), value);

    public void SetDefinitionPositionalMovementPositionProneMoveRate(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.PositionProneMoveRate), value);

    public void SetDefinitionPositionalMovementStandMoveMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.StandMoveMinSpeed), value);

    public void SetDefinitionPositionalMovementDuckedMoveMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.DuckedMoveMinSpeed), value);

    public void SetDefinitionPositionalMovementProneMoveMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.ProneMoveMinSpeed), value);

    public void SetDefinitionPositionalMovementPositionRotationRate(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.PositionRotationRate), value);

    public void SetDefinitionPositionalMovementPositionProneRotationRate(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.PositionProneRotationRate), value);

    public void SetDefinitionPositionalMovementStandRotationMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.StandRotationMinSpeed), value);

    public void SetDefinitionPositionalMovementDuckedRotationMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.DuckedRotationMinSpeed), value);

    public void SetDefinitionPositionalMovementProneRotationMinSpeed(float value) =>
        SetPositionalMovementField(nameof(WeaponPositionalMovementFields.ProneRotationMinSpeed), value);

    private void SetIconsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Icons), CopyWith(RequireDefinition().Icons, name, value));

    public void SetDefinitionIconsHudIcon(MaterialAsset? value) =>
        SetIconsField(nameof(WeaponIconPointers.HudIcon), value);

    public void SetDefinitionIconsHudIconRatio(WeaponIconRatio value) =>
        SetIconsField(nameof(WeaponIconPointers.HudIconRatio), value);

    public void SetDefinitionIconsPickupIcon(MaterialAsset? value) =>
        SetIconsField(nameof(WeaponIconPointers.PickupIcon), value);

    public void SetDefinitionIconsPickupIconRatio(WeaponIconRatio value) =>
        SetIconsField(nameof(WeaponIconPointers.PickupIconRatio), value);

    public void SetDefinitionIconsAmmoCounterIcon(MaterialAsset? value) =>
        SetIconsField(nameof(WeaponIconPointers.AmmoCounterIcon), value);

    public void SetDefinitionIconsAmmoCounterIconRatio(WeaponIconRatio value) =>
        SetIconsField(nameof(WeaponIconPointers.AmmoCounterIconRatio), value);

    public void SetDefinitionIconsAmmoCounterClip(AmmoCounterClipType value) =>
        SetIconsField(nameof(WeaponIconPointers.AmmoCounterClip), value);

    public void SetDefinitionIconsStartAmmo(int value) =>
        SetIconsField(nameof(WeaponIconPointers.StartAmmo), value);

    private void SetAmmoField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Ammo), CopyWith(RequireDefinition().Ammo, name, value));

    public void SetDefinitionAmmoAmmoName(string? value) =>
        SetAmmoField(nameof(WeaponAmmoFields.AmmoName), value);

    public void SetDefinitionAmmoAmmoIndex(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.AmmoIndex), value);

    public void SetDefinitionAmmoClipName(string? value) =>
        SetAmmoField(nameof(WeaponAmmoFields.ClipName), value);

    public void SetDefinitionAmmoClipIndex(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.ClipIndex), value);

    public void SetDefinitionAmmoMaxAmmo(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.MaxAmmo), value);

    public void SetDefinitionAmmoShotCount(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.ShotCount), value);

    public void SetDefinitionAmmoSharedAmmoCapName(string? value) =>
        SetAmmoField(nameof(WeaponAmmoFields.SharedAmmoCapName), value);

    public void SetDefinitionAmmoSharedAmmoCapIndex(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.SharedAmmoCapIndex), value);

    public void SetDefinitionAmmoSharedAmmoCap(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.SharedAmmoCap), value);

    public void SetDefinitionAmmoDamage(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.Damage), value);

    public void SetDefinitionAmmoPlayerDamage(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.PlayerDamage), value);

    public void SetDefinitionAmmoMeleeDamage(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.MeleeDamage), value);

    public void SetDefinitionAmmoDamageType(int value) =>
        SetAmmoField(nameof(WeaponAmmoFields.DamageType), value);

    private void SetOverlayField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Overlay), CopyWith(RequireDefinition().Overlay, name, value));

    public void SetDefinitionOverlayMaterial(MaterialAsset? value) =>
        SetOverlayField(nameof(WeaponOverlayFields.Material), value);

    public void SetDefinitionOverlayMaterialLowRes(MaterialAsset? value) =>
        SetOverlayField(nameof(WeaponOverlayFields.MaterialLowRes), value);

    public void SetDefinitionOverlayMaterialEmp(MaterialAsset? value) =>
        SetOverlayField(nameof(WeaponOverlayFields.MaterialEmp), value);

    public void SetDefinitionOverlayMaterialEmpLowRes(MaterialAsset? value) =>
        SetOverlayField(nameof(WeaponOverlayFields.MaterialEmpLowRes), value);

    public void SetDefinitionOverlayReticle(WeaponOverlayReticle value) =>
        SetOverlayField(nameof(WeaponOverlayFields.Reticle), value);

    public void SetDefinitionOverlayInterface(WeaponOverlayInterface value) =>
        SetOverlayField(nameof(WeaponOverlayFields.Interface), value);

    public void SetDefinitionOverlayWidth(float value) =>
        SetOverlayField(nameof(WeaponOverlayFields.Width), value);

    public void SetDefinitionOverlayHeight(float value) =>
        SetOverlayField(nameof(WeaponOverlayFields.Height), value);

    public void SetDefinitionOverlayWidthSplitscreen(float value) =>
        SetOverlayField(nameof(WeaponOverlayFields.WidthSplitscreen), value);

    public void SetDefinitionOverlayHeightSplitscreen(float value) =>
        SetOverlayField(nameof(WeaponOverlayFields.HeightSplitscreen), value);

    private void SetTimingField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Timing), CopyWith(RequireDefinition().Timing, name, value));

    public void SetDefinitionTimingFireDelay(int value) =>
        SetTimingField(nameof(WeaponTimingFields.FireDelay), value);

    public void SetDefinitionTimingMeleeDelay(int value) =>
        SetTimingField(nameof(WeaponTimingFields.MeleeDelay), value);

    public void SetDefinitionTimingMeleeChargeDelay(int value) =>
        SetTimingField(nameof(WeaponTimingFields.MeleeChargeDelay), value);

    public void SetDefinitionTimingDetonateDelay(int value) =>
        SetTimingField(nameof(WeaponTimingFields.DetonateDelay), value);

    public void SetDefinitionTimingRechamberTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.RechamberTime), value);

    public void SetDefinitionTimingRechamberTimeOneHanded(int value) =>
        SetTimingField(nameof(WeaponTimingFields.RechamberTimeOneHanded), value);

    public void SetDefinitionTimingRechamberBoltTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.RechamberBoltTime), value);

    public void SetDefinitionTimingHoldFireTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.HoldFireTime), value);

    public void SetDefinitionTimingDetonateTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.DetonateTime), value);

    public void SetDefinitionTimingMeleeTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.MeleeTime), value);

    public void SetDefinitionTimingMeleeChargeTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.MeleeChargeTime), value);

    public void SetDefinitionTimingReloadTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadTime), value);

    public void SetDefinitionTimingReloadShowRocketTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadShowRocketTime), value);

    public void SetDefinitionTimingReloadEmptyTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadEmptyTime), value);

    public void SetDefinitionTimingReloadAddTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadAddTime), value);

    public void SetDefinitionTimingReloadStartTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadStartTime), value);

    public void SetDefinitionTimingReloadStartAddTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadStartAddTime), value);

    public void SetDefinitionTimingReloadEndTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.ReloadEndTime), value);

    public void SetDefinitionTimingDropTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.DropTime), value);

    public void SetDefinitionTimingRaiseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.RaiseTime), value);

    public void SetDefinitionTimingAltDropTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.AltDropTime), value);

    public void SetDefinitionTimingQuickDropTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.QuickDropTime), value);

    public void SetDefinitionTimingQuickRaiseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.QuickRaiseTime), value);

    public void SetDefinitionTimingBreachRaiseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.BreachRaiseTime), value);

    public void SetDefinitionTimingEmptyRaiseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.EmptyRaiseTime), value);

    public void SetDefinitionTimingEmptyDropTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.EmptyDropTime), value);

    public void SetDefinitionTimingSprintInTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.SprintInTime), value);

    public void SetDefinitionTimingSprintLoopTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.SprintLoopTime), value);

    public void SetDefinitionTimingSprintOutTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.SprintOutTime), value);

    public void SetDefinitionTimingStunnedTimeBegin(int value) =>
        SetTimingField(nameof(WeaponTimingFields.StunnedTimeBegin), value);

    public void SetDefinitionTimingStunnedTimeLoop(int value) =>
        SetTimingField(nameof(WeaponTimingFields.StunnedTimeLoop), value);

    public void SetDefinitionTimingStunnedTimeEnd(int value) =>
        SetTimingField(nameof(WeaponTimingFields.StunnedTimeEnd), value);

    public void SetDefinitionTimingNightVisionWearTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionWearTime), value);

    public void SetDefinitionTimingNightVisionWearTimeFadeOutEnd(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionWearTimeFadeOutEnd), value);

    public void SetDefinitionTimingNightVisionWearTimePowerUp(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionWearTimePowerUp), value);

    public void SetDefinitionTimingNightVisionRemoveTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionRemoveTime), value);

    public void SetDefinitionTimingNightVisionRemoveTimePowerDown(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionRemoveTimePowerDown), value);

    public void SetDefinitionTimingNightVisionRemoveTimeFadeInStart(int value) =>
        SetTimingField(nameof(WeaponTimingFields.NightVisionRemoveTimeFadeInStart), value);

    public void SetDefinitionTimingFuseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.FuseTime), value);

    public void SetDefinitionTimingAiFuseTime(int value) =>
        SetTimingField(nameof(WeaponTimingFields.AiFuseTime), value);

    private void SetAimMovementTuningField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.AimMovementTuning),
            CopyWith(RequireDefinition().AimMovementTuning, name, value));

    public void SetDefinitionAimMovementTuningAutoAimRange(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AutoAimRange), value);

    public void SetDefinitionAimMovementTuningAimAssistRange(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AimAssistRange), value);

    public void SetDefinitionAimMovementTuningAimAssistRangeAds(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AimAssistRangeAds), value);

    public void SetDefinitionAimMovementTuningEnemyCrosshairRange(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.EnemyCrosshairRange), value);

    public void SetDefinitionAimMovementTuningMoveSpeedScale(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.MoveSpeedScale), value);

    public void SetDefinitionAimMovementTuningAdsMoveSpeedScale(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AdsMoveSpeedScale), value);

    public void SetDefinitionAimMovementTuningSprintDurationScale(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.SprintDurationScale), value);

    public void SetDefinitionAimMovementTuningAdsZoomInFraction(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AdsZoomInFraction), value);

    public void SetDefinitionAimMovementTuningAdsZoomOutFraction(float value) =>
        SetAimMovementTuningField(nameof(WeaponAimMovementTuningFields.AdsZoomOutFraction), value);

    private void SetAdsViewAndSpreadField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.AdsViewAndSpread),
            CopyWith(RequireDefinition().AdsViewAndSpread, name, value));

    public void SetDefinitionAdsViewAndSpreadAdsBobFactor(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsBobFactor), value);

    public void SetDefinitionAdsViewAndSpreadAdsViewBobMultiplier(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsViewBobMultiplier), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadStandMin(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadStandMin), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadDuckedMin(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadDuckedMin), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadProneMin(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadProneMin), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadStandMax(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadStandMax), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadDuckedMax(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadDuckedMax), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadProneMax(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadProneMax), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadDecayRate(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadDecayRate), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadFireAdd(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadFireAdd), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadTurnAdd(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadTurnAdd), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadMoveAdd(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadMoveAdd), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadDuckedDecay(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadDuckedDecay), value);

    public void SetDefinitionAdsViewAndSpreadHipSpreadProneDecay(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipSpreadProneDecay), value);

    public void SetDefinitionAdsViewAndSpreadHipReticleSidePosition(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipReticleSidePosition), value);

    public void SetDefinitionAdsViewAndSpreadAdsIdleAmount(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsIdleAmount), value);

    public void SetDefinitionAdsViewAndSpreadHipIdleAmount(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipIdleAmount), value);

    public void SetDefinitionAdsViewAndSpreadAdsIdleSpeed(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsIdleSpeed), value);

    public void SetDefinitionAdsViewAndSpreadHipIdleSpeed(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.HipIdleSpeed), value);

    public void SetDefinitionAdsViewAndSpreadIdleCrouchFactor(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.IdleCrouchFactor), value);

    public void SetDefinitionAdsViewAndSpreadIdleProneFactor(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.IdleProneFactor), value);

    public void SetDefinitionAdsViewAndSpreadGunMaxPitch(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.GunMaxPitch), value);

    public void SetDefinitionAdsViewAndSpreadGunMaxYaw(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.GunMaxYaw), value);

    public void SetDefinitionAdsViewAndSpreadSwayMaxAngle(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayMaxAngle), value);

    public void SetDefinitionAdsViewAndSpreadSwayLerpSpeed(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayLerpSpeed), value);

    public void SetDefinitionAdsViewAndSpreadSwayPitchScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayPitchScale), value);

    public void SetDefinitionAdsViewAndSpreadSwayYawScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayYawScale), value);

    public void SetDefinitionAdsViewAndSpreadSwayHorizontalScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayHorizontalScale), value);

    public void SetDefinitionAdsViewAndSpreadSwayVerticalScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayVerticalScale), value);

    public void SetDefinitionAdsViewAndSpreadSwayShellShockScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.SwayShellShockScale), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayMaxAngle(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayMaxAngle), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayLerpSpeed(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayLerpSpeed), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayPitchScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayPitchScale), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayYawScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayYawScale), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayHorizontalScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayHorizontalScale), value);

    public void SetDefinitionAdsViewAndSpreadAdsSwayVerticalScale(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsSwayVerticalScale), value);

    public void SetDefinitionAdsViewAndSpreadAdsViewErrorMin(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsViewErrorMin), value);

    public void SetDefinitionAdsViewAndSpreadAdsViewErrorMax(float value) =>
        SetAdsViewAndSpreadField(nameof(WeaponAdsViewAndSpreadFields.AdsViewErrorMax), value);

    private void SetPhysicsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Physics), CopyWith(RequireDefinition().Physics, name, value));

    public void SetDefinitionPhysicsDualWieldViewModelOffset(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.DualWieldViewModelOffset), value);

    public void SetDefinitionPhysicsKillIconRatio(WeaponIconRatio value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.KillIconRatio), value);

    public void SetDefinitionPhysicsReloadAmmoAdd(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ReloadAmmoAdd), value);

    public void SetDefinitionPhysicsReloadStartAdd(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ReloadStartAdd), value);

    public void SetDefinitionPhysicsAmmoDropStockMin(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.AmmoDropStockMin), value);

    public void SetDefinitionPhysicsAmmoDropClipPercentMin(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.AmmoDropClipPercentMin), value);

    public void SetDefinitionPhysicsAmmoDropClipPercentMax(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.AmmoDropClipPercentMax), value);

    public void SetDefinitionPhysicsExplosionRadius(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ExplosionRadius), value);

    public void SetDefinitionPhysicsExplosionRadiusMin(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ExplosionRadiusMin), value);

    public void SetDefinitionPhysicsExplosionInnerDamage(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ExplosionInnerDamage), value);

    public void SetDefinitionPhysicsExplosionOuterDamage(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ExplosionOuterDamage), value);

    public void SetDefinitionPhysicsDamageConeAngle(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.DamageConeAngle), value);

    public void SetDefinitionPhysicsBulletExplosionDamageMultiplier(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.BulletExplosionDamageMultiplier), value);

    public void SetDefinitionPhysicsBulletExplosionRadiusMultiplier(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.BulletExplosionRadiusMultiplier), value);

    public void SetDefinitionPhysicsProjectileSpeed(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileSpeed), value);

    public void SetDefinitionPhysicsProjectileSpeedUp(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileSpeedUp), value);

    public void SetDefinitionPhysicsProjectileSpeedForward(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileSpeedForward), value);

    public void SetDefinitionPhysicsProjectileActivateDistance(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileActivateDistance), value);

    public void SetDefinitionPhysicsProjectileLifetime(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileLifetime), value);

    public void SetDefinitionPhysicsTimeToAccelerate(int value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.TimeToAccelerate), value);

    public void SetDefinitionPhysicsProjectileCurvature(float value) =>
        SetPhysicsField(nameof(WeaponPhysicsFields.ProjectileCurvature), value);

    private void SetProjectileField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Projectile), CopyWith(RequireDefinition().Projectile, name, value));

    public void SetDefinitionProjectileModel(XModelAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.Model), value);

    public void SetDefinitionProjectileExplosion(WeaponProjectileExplosion value) =>
        SetProjectileField(nameof(WeaponProjectileFields.Explosion), value);

    public void SetDefinitionProjectileExplosionEffect(FxEffectDefAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.ExplosionEffect), value);

    public void SetDefinitionProjectileDudEffect(FxEffectDefAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.DudEffect), value);

    public void SetDefinitionProjectileExplosionSound(string? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.ExplosionSound), value);

    public void SetDefinitionProjectileDudSound(string? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.DudSound), value);

    public void SetDefinitionProjectileStickiness(WeaponStickiness value) =>
        SetProjectileField(nameof(WeaponProjectileFields.Stickiness), value);

    public void SetDefinitionProjectileLowAmmoWarningThreshold(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.LowAmmoWarningThreshold), value);

    public void SetDefinitionProjectileRicochetChance(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.RicochetChance), value);

    public void SetDefinitionProjectileParallelBounce(int index, float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.ParallelBounce),
            ReplaceItem(RequireDefinition().Projectile.ParallelBounce, index, value));

    public void SetDefinitionProjectilePerpendicularBounce(int index, float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.PerpendicularBounce),
            ReplaceItem(RequireDefinition().Projectile.PerpendicularBounce, index, value));

    public void SetDefinitionProjectileTrailEffect(FxEffectDefAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.TrailEffect), value);

    public void SetDefinitionProjectileBeaconEffect(FxEffectDefAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.BeaconEffect), value);

    public void SetDefinitionProjectileProjectileColor(Vec3 value) =>
        SetProjectileField(nameof(WeaponProjectileFields.ProjectileColor), value);

    public void SetDefinitionProjectileGuidedMissileType(GuidedMissileType value) =>
        SetProjectileField(nameof(WeaponProjectileFields.GuidedMissileType), value);

    public void SetDefinitionProjectileMaxSteeringAcceleration(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.MaxSteeringAcceleration), value);

    public void SetDefinitionProjectileIgnitionDelay(int value) =>
        SetProjectileField(nameof(WeaponProjectileFields.IgnitionDelay), value);

    public void SetDefinitionProjectileIgnitionEffect(FxEffectDefAsset? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.IgnitionEffect), value);

    public void SetDefinitionProjectileIgnitionSound(string? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.IgnitionSound), value);

    public void SetDefinitionProjectileAdsAimPitch(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.AdsAimPitch), value);

    public void SetDefinitionProjectileAdsCrosshairInFraction(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.AdsCrosshairInFraction), value);

    public void SetDefinitionProjectileAdsCrosshairOutFraction(float value) =>
        SetProjectileField(nameof(WeaponProjectileFields.AdsCrosshairOutFraction), value);

    private void SetGunKickAndDistanceField(string name, object? value) =>
        SetProjectileField(nameof(WeaponProjectileFields.GunKickAndDistance),
            CopyWith(RequireDefinition().Projectile.GunKickAndDistance, name, value));

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickReducedKickBullets(int value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickReducedKickBullets), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickReducedKickPercent(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickReducedKickPercent), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickPitchMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickPitchMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickPitchMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickPitchMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickYawMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickYawMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickYawMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickYawMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickAcceleration(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickAcceleration), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickSpeedMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickSpeedMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickSpeedDecay(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickSpeedDecay), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsGunKickStaticDecay(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsGunKickStaticDecay), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewKickPitchMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewKickPitchMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewKickPitchMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewKickPitchMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewKickYawMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewKickYawMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewKickYawMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewKickYawMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewScatterMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewScatterMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsViewScatterMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsViewScatterMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceAdsSpread(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.AdsSpread), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickReducedKickBullets(int value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickReducedKickBullets), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickReducedKickPercent(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickReducedKickPercent), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickPitchMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickPitchMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickPitchMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickPitchMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickYawMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickYawMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickYawMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickYawMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickAcceleration(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickAcceleration), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickSpeedMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickSpeedMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickSpeedDecay(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickSpeedDecay), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipGunKickStaticDecay(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipGunKickStaticDecay), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewKickPitchMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewKickPitchMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewKickPitchMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewKickPitchMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewKickYawMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewKickYawMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewKickYawMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewKickYawMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewScatterMin(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewScatterMin), value);

    public void SetDefinitionProjectileGunKickAndDistanceHipViewScatterMax(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.HipViewScatterMax), value);

    public void SetDefinitionProjectileGunKickAndDistanceFightDistance(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.FightDistance), value);

    public void SetDefinitionProjectileGunKickAndDistanceMaxDistance(float value) =>
        SetGunKickAndDistanceField(nameof(WeaponGunKickAndDistanceFields.MaxDistance), value);

    private void SetAccuracyField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Accuracy), CopyWith(RequireDefinition().Accuracy, name, value));

    public void SetDefinitionAccuracyAiVsAiGraphName(string? value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.AiVsAiGraphName), value);

    public void SetDefinitionAccuracyAiVsPlayerGraphName(string? value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.AiVsPlayerGraphName), value);

    public void SetDefinitionAccuracyOriginalAiVsAiGraphKnots(int index, Vec2 value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.OriginalAiVsAiGraphKnots),
            ReplaceItem(RequireDefinition().Accuracy.OriginalAiVsAiGraphKnots, index, value));

    public void SetDefinitionAccuracyOriginalAiVsPlayerGraphKnots(int index, Vec2 value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.OriginalAiVsPlayerGraphKnots),
            ReplaceItem(RequireDefinition().Accuracy.OriginalAiVsPlayerGraphKnots, index, value));

    public void SetDefinitionAccuracyPositionReloadTransitionTime(int value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.PositionReloadTransitionTime), value);

    public void SetDefinitionAccuracyLeftArc(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.LeftArc), value);

    public void SetDefinitionAccuracyRightArc(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.RightArc), value);

    public void SetDefinitionAccuracyTopArc(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.TopArc), value);

    public void SetDefinitionAccuracyBottomArc(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.BottomArc), value);

    public void SetDefinitionAccuracyAccuracy(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.Accuracy), value);

    public void SetDefinitionAccuracyAiSpread(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.AiSpread), value);

    public void SetDefinitionAccuracyPlayerSpread(float value) =>
        SetAccuracyField(nameof(WeaponAccuracyFields.PlayerSpread), value);

    private void SetTurnSpeedAndRangeField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.TurnSpeedAndRange),
            CopyWith(RequireDefinition().TurnSpeedAndRange, name, value));

    public void SetDefinitionTurnSpeedAndRangeMinVerticalTurnSpeed(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.MinVerticalTurnSpeed), value);

    public void SetDefinitionTurnSpeedAndRangeMinHorizontalTurnSpeed(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.MinHorizontalTurnSpeed), value);

    public void SetDefinitionTurnSpeedAndRangeMaxVerticalTurnSpeed(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.MaxVerticalTurnSpeed), value);

    public void SetDefinitionTurnSpeedAndRangeMaxHorizontalTurnSpeed(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.MaxHorizontalTurnSpeed), value);

    public void SetDefinitionTurnSpeedAndRangePitchConvergenceTime(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.PitchConvergenceTime), value);

    public void SetDefinitionTurnSpeedAndRangeYawConvergenceTime(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.YawConvergenceTime), value);

    public void SetDefinitionTurnSpeedAndRangeSuppressionTime(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.SuppressionTime), value);

    public void SetDefinitionTurnSpeedAndRangeMaxRange(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.MaxRange), value);

    public void SetDefinitionTurnSpeedAndRangeAnimationHorizontalRotateIncrement(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.AnimationHorizontalRotateIncrement), value);

    public void SetDefinitionTurnSpeedAndRangePlayerPositionDistance(float value) =>
        SetTurnSpeedAndRangeField(nameof(WeaponTurnSpeedAndRangeFields.PlayerPositionDistance), value);

    private void SetHintsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Hints), CopyWith(RequireDefinition().Hints, name, value));

    public void SetDefinitionHintsUseHintString(string? value) =>
        SetHintsField(nameof(WeaponHintFields.UseHintString), value);

    public void SetDefinitionHintsDropHintString(string? value) =>
        SetHintsField(nameof(WeaponHintFields.DropHintString), value);

    public void SetDefinitionHintsUseHintStringIndex(int value) =>
        SetHintsField(nameof(WeaponHintFields.UseHintStringIndex), value);

    public void SetDefinitionHintsDropHintStringIndex(int value) =>
        SetHintsField(nameof(WeaponHintFields.DropHintStringIndex), value);

    public void SetDefinitionHintsHorizontalViewJitter(float value) =>
        SetHintsField(nameof(WeaponHintFields.HorizontalViewJitter), value);

    public void SetDefinitionHintsVerticalViewJitter(float value) =>
        SetHintsField(nameof(WeaponHintFields.VerticalViewJitter), value);

    public void SetDefinitionHintsScanSpeed(float value) =>
        SetHintsField(nameof(WeaponHintFields.ScanSpeed), value);

    public void SetDefinitionHintsScanAcceleration(float value) =>
        SetHintsField(nameof(WeaponHintFields.ScanAcceleration), value);

    public void SetDefinitionHintsScanPauseTime(int value) =>
        SetHintsField(nameof(WeaponHintFields.ScanPauseTime), value);

    private void SetRumbleField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Rumble), CopyWith(RequireDefinition().Rumble, name, value));

    public void SetDefinitionRumbleFireRumble(string? value) =>
        SetRumbleField(nameof(WeaponRumbleFields.FireRumble), value);

    public void SetDefinitionRumbleMeleeImpactRumble(string? value) =>
        SetRumbleField(nameof(WeaponRumbleFields.MeleeImpactRumble), value);

    private void SetTurretField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.Turret), CopyWith(RequireDefinition().Turret, name, value));

    public void SetDefinitionTurretOverheatSound(string? value) =>
        SetTurretField(nameof(WeaponTurretFields.OverheatSound), value);

    public void SetDefinitionTurretOverheatEffect(FxEffectDefAsset? value) =>
        SetTurretField(nameof(WeaponTurretFields.OverheatEffect), value);

    public void SetDefinitionTurretBarrelSpinRumble(string? value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinRumble), value);

    public void SetDefinitionTurretBarrelSpinSpeed(float value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinSpeed), value);

    public void SetDefinitionTurretBarrelSpinUpTime(float value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinUpTime), value);

    public void SetDefinitionTurretBarrelSpinDownTime(float value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinDownTime), value);

    public void SetDefinitionTurretBarrelSpinMaxSound(string? value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinMaxSound), value);

    public void SetDefinitionTurretBarrelSpinUpSounds(int index, WeaponSoundAliasField value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinUpSounds),
            ReplaceItem(RequireDefinition().Turret.BarrelSpinUpSounds, index, value));

    public void SetDefinitionTurretBarrelSpinDownSounds(int index, WeaponSoundAliasField value) =>
        SetTurretField(nameof(WeaponTurretFields.BarrelSpinDownSounds),
            ReplaceItem(RequireDefinition().Turret.BarrelSpinDownSounds, index, value));

    private void SetMissileConeSoundField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.MissileConeSound),
            CopyWith(RequireDefinition().MissileConeSound, name, value));

    public void SetDefinitionMissileConeSoundAlias(string? value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.Alias), value);

    public void SetDefinitionMissileConeSoundAliasAtBase(string? value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.AliasAtBase), value);

    public void SetDefinitionMissileConeSoundRadiusAtTop(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.RadiusAtTop), value);

    public void SetDefinitionMissileConeSoundRadiusAtBase(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.RadiusAtBase), value);

    public void SetDefinitionMissileConeSoundHeight(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.Height), value);

    public void SetDefinitionMissileConeSoundOriginOffset(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.OriginOffset), value);

    public void SetDefinitionMissileConeSoundVolumeScaleAtCore(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.VolumeScaleAtCore), value);

    public void SetDefinitionMissileConeSoundVolumeScaleAtEdge(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.VolumeScaleAtEdge), value);

    public void SetDefinitionMissileConeSoundVolumeScaleCoreSize(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.VolumeScaleCoreSize), value);

    public void SetDefinitionMissileConeSoundPitchAtTop(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.PitchAtTop), value);

    public void SetDefinitionMissileConeSoundPitchAtBottom(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.PitchAtBottom), value);

    public void SetDefinitionMissileConeSoundPitchTopSize(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.PitchTopSize), value);

    public void SetDefinitionMissileConeSoundPitchBottomSize(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.PitchBottomSize), value);

    public void SetDefinitionMissileConeSoundCrossfadeTopSize(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.CrossfadeTopSize), value);

    public void SetDefinitionMissileConeSoundCrossfadeBottomSize(float value) =>
        SetMissileConeSoundField(nameof(WeaponMissileConeSoundFields.CrossfadeBottomSize), value);

    private void SetTailFlagsField(string name, object? value) =>
        SetDefinitionField(nameof(WeaponDef.TailFlags), CopyWith(RequireDefinition().TailFlags, name, value));

    public void SetDefinitionTailFlagsSharedAmmo(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.SharedAmmo), value);

    public void SetDefinitionTailFlagsLockonSupported(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.LockonSupported), value);

    public void SetDefinitionTailFlagsRequireLockonToFire(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.RequireLockonToFire), value);

    public void SetDefinitionTailFlagsBigExplosion(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.BigExplosion), value);

    public void SetDefinitionTailFlagsNoAdsWhenMagEmpty(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.NoAdsWhenMagEmpty), value);

    public void SetDefinitionTailFlagsAvoidDropCleanup(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.AvoidDropCleanup), value);

    public void SetDefinitionTailFlagsInheritsPerks(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.InheritsPerks), value);

    public void SetDefinitionTailFlagsCrosshairColorChange(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.CrosshairColorChange), value);

    public void SetDefinitionTailFlagsRifleBullet(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.RifleBullet), value);

    public void SetDefinitionTailFlagsArmorPiercing(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.ArmorPiercing), value);

    public void SetDefinitionTailFlagsBoltAction(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.BoltAction), value);

    public void SetDefinitionTailFlagsAimDownSight(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.AimDownSight), value);

    public void SetDefinitionTailFlagsRechamberWhileAds(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.RechamberWhileAds), value);

    public void SetDefinitionTailFlagsBulletExplosiveDamage(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.BulletExplosiveDamage), value);

    public void SetDefinitionTailFlagsCookOffHold(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.CookOffHold), value);

    public void SetDefinitionTailFlagsClipOnly(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.ClipOnly), value);

    public void SetDefinitionTailFlagsNoAmmoPickup(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.NoAmmoPickup), value);

    public void SetDefinitionTailFlagsAdsFireOnly(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.AdsFireOnly), value);

    public void SetDefinitionTailFlagsCancelAutoHolsterWhenEmpty(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.CancelAutoHolsterWhenEmpty), value);

    public void SetDefinitionTailFlagsDisableSwitchToWhenEmpty(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.DisableSwitchToWhenEmpty), value);

    public void SetDefinitionTailFlagsSuppressAmmoReserveDisplay(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.SuppressAmmoReserveDisplay), value);

    public void SetDefinitionTailFlagsLaserSightDuringNightvision(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.LaserSightDuringNightvision), value);

    public void SetDefinitionTailFlagsMarkableViewmodel(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.MarkableViewmodel), value);

    public void SetDefinitionTailFlagsNoDualWield(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.NoDualWield), value);

    public void SetDefinitionTailFlagsFlipKillIcon(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.FlipKillIcon), value);

    public void SetDefinitionTailFlagsNoPartialReload(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.NoPartialReload), value);

    public void SetDefinitionTailFlagsSegmentedReload(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.SegmentedReload), value);

    public void SetDefinitionTailFlagsBlocksProne(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.BlocksProne), value);

    public void SetDefinitionTailFlagsSilenced(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.Silenced), value);

    public void SetDefinitionTailFlagsIsRollingGrenade(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.IsRollingGrenade), value);

    public void SetDefinitionTailFlagsProjectileExplosionEffectForceNormalUp(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.ProjectileExplosionEffectForceNormalUp), value);

    public void SetDefinitionTailFlagsProjectileImpactExplode(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.ProjectileImpactExplode), value);

    public void SetDefinitionTailFlagsStickToPlayers(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.StickToPlayers), value);

    public void SetDefinitionTailFlagsHasDetonator(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.HasDetonator), value);

    public void SetDefinitionTailFlagsDisableFiring(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.DisableFiring), value);

    public void SetDefinitionTailFlagsTimedDetonation(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.TimedDetonation), value);

    public void SetDefinitionTailFlagsRotate(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.Rotate), value);

    public void SetDefinitionTailFlagsHoldButtonToThrow(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.HoldButtonToThrow), value);

    public void SetDefinitionTailFlagsFreezeMovementWhenFiring(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.FreezeMovementWhenFiring), value);

    public void SetDefinitionTailFlagsThermalScope(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.ThermalScope), value);

    public void SetDefinitionTailFlagsAltModeSameWeapon(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.AltModeSameWeapon), value);

    public void SetDefinitionTailFlagsTurretBarrelSpinEnabled(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.TurretBarrelSpinEnabled), value);

    public void SetDefinitionTailFlagsMissileConeSoundEnabled(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.MissileConeSoundEnabled), value);

    public void SetDefinitionTailFlagsMissileConeSoundPitchShiftEnabled(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.MissileConeSoundPitchShiftEnabled), value);

    public void SetDefinitionTailFlagsMissileConeSoundCrossfadeEnabled(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.MissileConeSoundCrossfadeEnabled), value);

    public void SetDefinitionTailFlagsOffhandHoldIsCancelable(byte value) =>
        SetTailFlagsField(nameof(WeaponTailFlags.OffhandHoldIsCancelable), value);
}
