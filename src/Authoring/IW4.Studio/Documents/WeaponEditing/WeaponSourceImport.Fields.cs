using System.Globalization;
using IW4.Game.Assets;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Tracer;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;

namespace IW4.Studio.Documents;

public static partial class WeaponSourceImport
{
    private static bool TryApplyField(
        WeaponDraft draft, string key, string value, Func<XAssetType, string, BaseAsset?> resolve)
    {
        float Float() => ParseFloat(value, key);
        byte Boolean() => ParseBoolean(value, key);
        int Milliseconds() => ParseMilliseconds(value, key);
        int Integer() => ParseInt(value, key);
        FxEffectDefAsset? Effect() => ResolveAsset<FxEffectDefAsset>(value, key, resolve, XAssetType.Fx);
        MaterialAsset? Material() => ResolveAsset<MaterialAsset>(value, key, resolve, XAssetType.Material);
        XModelAsset? Model() => ResolveAsset<XModelAsset>(value, key, resolve, XAssetType.XModel);

        switch (key)
        {
            case "AIOverlayDescription": draft.SetDefinitionOverlayDescription(NullableText(value)); break;
            case "accuracy": draft.SetDefinitionAccuracyAccuracy(Float()); break;
            case "activeReticleType":
                draft.SetDefinitionReticleActiveType(ParseEnum<ActiveReticleType>(value, key));
                break;
            case "adsAimPitch": draft.SetDefinitionProjectileAdsAimPitch(Float()); break;
            case "adsBobFactor": draft.SetDefinitionAdsViewAndSpreadAdsBobFactor(Float()); break;
            case "adsCrosshairInFrac": draft.SetDefinitionProjectileAdsCrosshairInFraction(Float()); break;
            case "adsCrosshairOutFrac": draft.SetDefinitionProjectileAdsCrosshairOutFraction(Float()); break;
            case "adsDofEnd": draft.SetVariantAdsDofEnd(Float()); break;
            case "adsDofStart": draft.SetVariantAdsDofStart(Float()); break;
            case "adsFire": draft.SetDefinitionTailFlagsAdsFireOnly(Boolean()); break;
            case "adsGunKickAccel":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickAcceleration(Float());
                break;
            case "adsGunKickPitchMax":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickPitchMax(Float());
                break;
            case "adsGunKickPitchMin":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickPitchMin(Float());
                break;
            case "adsGunKickReducedKickBullets":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickReducedKickBullets(Integer());
                break;
            case "adsGunKickReducedKickPercent":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickReducedKickPercent(Float());
                break;
            case "adsGunKickSpeedDecay":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickSpeedDecay(Float());
                break;
            case "adsGunKickSpeedMax":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickSpeedMax(Float());
                break;
            case "adsGunKickStaticDecay":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickStaticDecay(Float());
                break;
            case "adsGunKickYawMax": draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickYawMax(Float()); break;
            case "adsGunKickYawMin": draft.SetDefinitionProjectileGunKickAndDistanceAdsGunKickYawMin(Float()); break;
            case "adsIdleAmount": draft.SetDefinitionAdsViewAndSpreadAdsIdleAmount(Float()); break;
            case "adsIdleSpeed": draft.SetDefinitionAdsViewAndSpreadAdsIdleSpeed(Float()); break;
            case "adsMoveSpeedScale": draft.SetDefinitionAimMovementTuningAdsMoveSpeedScale(Float()); break;
            case "adsOverlayHeight": draft.SetDefinitionOverlayHeight(Float()); break;
            case "adsOverlayHeightSplitscreen": draft.SetDefinitionOverlayHeightSplitscreen(Float()); break;
            case "adsOverlayInterface":
                draft.SetDefinitionOverlayInterface(ParseEnum<WeaponOverlayInterface>(value, key));
                break;
            case "adsOverlayReticle":
                draft.SetDefinitionOverlayReticle(ParseEnum<WeaponOverlayReticle>(value, key));
                break;
            case "adsOverlayShader": draft.SetDefinitionOverlayMaterial(Material()); break;
            case "adsOverlayShaderEMP": draft.SetDefinitionOverlayMaterialEmp(Material()); break;
            case "adsOverlayShaderEMPLowRes": draft.SetDefinitionOverlayMaterialEmpLowRes(Material()); break;
            case "adsOverlayShaderLowRes": draft.SetDefinitionOverlayMaterialLowRes(Material()); break;
            case "adsOverlayWidth": draft.SetDefinitionOverlayWidth(Float()); break;
            case "adsOverlayWidthSplitscreen": draft.SetDefinitionOverlayWidthSplitscreen(Float()); break;
            case "adsReloadTransTime": draft.SetDefinitionAccuracyPositionReloadTransitionTime(Milliseconds()); break;
            case "adsSpread": draft.SetDefinitionProjectileGunKickAndDistanceAdsSpread(Float()); break;
            case "adsSwayHorizScale": draft.SetDefinitionAdsViewAndSpreadAdsSwayHorizontalScale(Float()); break;
            case "adsSwayLerpSpeed": draft.SetDefinitionAdsViewAndSpreadAdsSwayLerpSpeed(Float()); break;
            case "adsSwayMaxAngle": draft.SetDefinitionAdsViewAndSpreadAdsSwayMaxAngle(Float()); break;
            case "adsSwayPitchScale": draft.SetDefinitionAdsViewAndSpreadAdsSwayPitchScale(Float()); break;
            case "adsSwayVertScale": draft.SetDefinitionAdsViewAndSpreadAdsSwayVerticalScale(Float()); break;
            case "adsSwayYawScale": draft.SetDefinitionAdsViewAndSpreadAdsSwayYawScale(Float()); break;
            case "adsTransInTime": draft.SetVariantAdsTransitionInTime(Milliseconds()); break;
            case "adsTransOutTime": draft.SetVariantAdsTransitionOutTime(Milliseconds()); break;
            case "adsViewBobMult": draft.SetDefinitionAdsViewAndSpreadAdsViewBobMultiplier(Float()); break;
            case "adsViewErrorMax": draft.SetDefinitionAdsViewAndSpreadAdsViewErrorMax(Float()); break;
            case "adsViewErrorMin": draft.SetDefinitionAdsViewAndSpreadAdsViewErrorMin(Float()); break;
            case "adsViewKickCenterSpeed": draft.SetVariantAdsViewKickCenterSpeed(Float()); break;
            case "adsViewKickPitchMax":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsViewKickPitchMax(Float());
                break;
            case "adsViewKickPitchMin":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsViewKickPitchMin(Float());
                break;
            case "adsViewKickYawMax":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsViewKickYawMax(Float());
                break;
            case "adsViewKickYawMin":
                draft.SetDefinitionProjectileGunKickAndDistanceAdsViewKickYawMin(Float());
                break;
            case "adsZoomFov": draft.SetVariantAdsZoomFov(Float()); break;
            case "adsZoomInFrac": draft.SetDefinitionAimMovementTuningAdsZoomInFraction(Float()); break;
            case "adsZoomOutFrac": draft.SetDefinitionAimMovementTuningAdsZoomOutFraction(Float()); break;
            case "aiSpread": draft.SetDefinitionAccuracyAiSpread(Float()); break;
            case "aifuseTime": draft.SetDefinitionTimingAiFuseTime(Milliseconds()); break;
            case "aimAssistRange": draft.SetDefinitionAimMovementTuningAimAssistRange(Float()); break;
            case "aimAssistRangeAds": draft.SetDefinitionAimMovementTuningAimAssistRangeAds(Float()); break;
            case "aimDownSight": draft.SetDefinitionTailFlagsAimDownSight(Boolean()); break;
            case "aimPadding": draft.SetDefinitionAimMovementTuningAimPadding(Float()); break;
            case "altDropTime": draft.SetDefinitionTimingAltDropTime(Milliseconds()); break;
            case "altModeSameWeapon": draft.SetDefinitionTailFlagsAltModeSameWeapon(Boolean()); break;
            case "altRaiseTime": draft.SetVariantAlternateRaiseTime(Milliseconds()); break;
            case "altWeapon": draft.SetVariantAlternateWeaponName(NullableText(value)); break;
            case "ammoCounterClip":
                draft.SetDefinitionIconsAmmoCounterClip(ParseEnum<AmmoCounterClipType>(value, key));
                break;
            case "ammoCounterIcon": draft.SetDefinitionIconsAmmoCounterIcon(Material()); break;
            case "ammoCounterIconRatio":
                draft.SetDefinitionIconsAmmoCounterIconRatio(ParseEnum<WeaponIconRatio>(value, key));
                break;
            case "ammoDropClipPercentMax":
                draft.SetDefinitionPhysicsAmmoDropClipPercentMax(ParseFloatBits(value, key));
                break;
            case "ammoDropClipPercentMin":
                draft.SetDefinitionPhysicsAmmoDropClipPercentMin(ParseFloatBits(value, key));
                break;
            case "ammoName": draft.SetDefinitionAmmoAmmoName(NullableText(value)); break;
            case "animHorRotateInc":
                draft.SetDefinitionTurnSpeedAndRangeAnimationHorizontalRotateIncrement(Float());
                break;
            case "armorPiercing": draft.SetDefinitionTailFlagsArmorPiercing(Boolean()); break;
            case "autoAimRange": draft.SetDefinitionAimMovementTuningAutoAimRange(Float()); break;
            case "avoidDropCleanup": draft.SetDefinitionTailFlagsAvoidDropCleanup(Boolean()); break;
            case "bBulletExplosiveDamage": draft.SetDefinitionTailFlagsBulletExplosiveDamage(Boolean()); break;
            case "bigExplosion": draft.SetDefinitionTailFlagsBigExplosion(Boolean()); break;
            case "blocksProne": draft.SetDefinitionTailFlagsBlocksProne(Boolean()); break;
            case "boltAction": draft.SetDefinitionTailFlagsBoltAction(Boolean()); break;
            case "bottomArc": draft.SetDefinitionAccuracyBottomArc(Float()); break;
            case "breachRaiseTime": draft.SetDefinitionTimingBreachRaiseTime(Milliseconds()); break;
            case "bulletExplDmgMult": draft.SetDefinitionPhysicsBulletExplosionDamageMultiplier(Float()); break;
            case "bulletExplRadiusMult": draft.SetDefinitionPhysicsBulletExplosionRadiusMultiplier(Float()); break;
            case "cancelAutoHolsterWhenEmpty":
                draft.SetDefinitionTailFlagsCancelAutoHolsterWhenEmpty(Boolean());
                break;
            case "clipName": draft.SetDefinitionAmmoClipName(NullableText(value)); break;
            case "clipOnly": draft.SetDefinitionTailFlagsClipOnly(Boolean()); break;
            case "clipSize": draft.SetVariantClipSize(Integer()); break;
            case "cookOffHold": draft.SetDefinitionTailFlagsCookOffHold(Boolean()); break;
            case "crosshairColorChange": draft.SetDefinitionTailFlagsCrosshairColorChange(Boolean()); break;
            case "damage": draft.SetDefinitionAmmoDamage(Integer()); break;
            case "damageConeAngle": draft.SetDefinitionPhysicsDamageConeAngle(Float()); break;
            case "destabilizationCurvatureMax": draft.SetDefinitionDestabilizationCurvatureMax(Float()); break;
            case "destabilizationRateTime": draft.SetDefinitionDestabilizationRateTime(Float()); break;
            case "destabilizeDistance": draft.SetDefinitionDestabilizeDistance(Integer()); break;
            case "detonateDelay": draft.SetDefinitionTimingDetonateDelay(Milliseconds()); break;
            case "detonateTime": draft.SetDefinitionTimingDetonateTime(Milliseconds()); break;
            case "disableFiring": draft.SetDefinitionTailFlagsDisableFiring(Boolean()); break;
            case "disableSwitchToWhenEmpty": draft.SetDefinitionTailFlagsDisableSwitchToWhenEmpty(Boolean()); break;
            case "displayName": draft.SetVariantDisplayName(NullableText(value)); break;
            case "dpadIcon": draft.SetVariantDpadIcon(Material()); break;
            case "dpadIconRatio": draft.SetVariantDpadIconRatio(ParseEnum<WeaponIconRatio>(value, key)); break;
            case "dpadIconShowsAmmo": draft.SetVariantDpadIconShowsAmmo(Boolean()); break;
            case "dropAmmoMax": draft.SetVariantAmmoDropStockMax(Integer()); break;
            case "dropAmmoMin": draft.SetDefinitionPhysicsAmmoDropStockMin(Integer()); break;
            case "dropHintString": draft.SetDefinitionHintsDropHintString(NullableText(value)); break;
            case "dropTime": draft.SetDefinitionTimingDropTime(Milliseconds()); break;
            case "dualWieldViewModelOffset": draft.SetDefinitionPhysicsDualWieldViewModelOffset(Float()); break;
            case "duckedMoveF":
                draft.SetDefinitionViewMovementDuckedMove(
                    draft.Definition!.ViewMovement.DuckedMove with { X = Float() });
                break;
            case "duckedMoveMinSpeed": draft.SetDefinitionPositionalMovementDuckedMoveMinSpeed(Float()); break;
            case "duckedMoveR":
                draft.SetDefinitionViewMovementDuckedMove(
                    draft.Definition!.ViewMovement.DuckedMove with { Y = Float() });
                break;
            case "duckedMoveU":
                draft.SetDefinitionViewMovementDuckedMove(
                    draft.Definition!.ViewMovement.DuckedMove with { Z = Float() });
                break;
            case "duckedOfsF":
                draft.SetDefinitionViewMovementDuckedOffset(
                    draft.Definition!.ViewMovement.DuckedOffset with { X = Float() });
                break;
            case "duckedOfsR":
                draft.SetDefinitionViewMovementDuckedOffset(
                    draft.Definition!.ViewMovement.DuckedOffset with { Y = Float() });
                break;
            case "duckedOfsU":
                draft.SetDefinitionViewMovementDuckedOffset(
                    draft.Definition!.ViewMovement.DuckedOffset with { Z = Float() });
                break;
            case "duckedRotMinSpeed": draft.SetDefinitionPositionalMovementDuckedRotationMinSpeed(Float()); break;
            case "duckedRotP":
                draft.SetDefinitionViewMovementDuckedRotation(
                    draft.Definition!.ViewMovement.DuckedRotation with { X = Float() });
                break;
            case "duckedRotR":
                draft.SetDefinitionViewMovementDuckedRotation(
                    draft.Definition!.ViewMovement.DuckedRotation with { Z = Float() });
                break;
            case "duckedRotY":
                draft.SetDefinitionViewMovementDuckedRotation(
                    draft.Definition!.ViewMovement.DuckedRotation with { Y = Float() });
                break;
            case "emptyDropTime": draft.SetDefinitionTimingEmptyDropTime(Milliseconds()); break;
            case "emptyRaiseTime": draft.SetDefinitionTimingEmptyRaiseTime(Milliseconds()); break;
            case "enemyCrosshairRange": draft.SetDefinitionAimMovementTuningEnemyCrosshairRange(Float()); break;
            case "enhanced": draft.SetVariantEnhanced(Boolean()); break;
            case "explosionInnerDamage": draft.SetDefinitionPhysicsExplosionInnerDamage(Integer()); break;
            case "explosionOuterDamage": draft.SetDefinitionPhysicsExplosionOuterDamage(Integer()); break;
            case "explosionRadius": draft.SetDefinitionPhysicsExplosionRadius(Integer()); break;
            case "explosionRadiusMin": draft.SetDefinitionPhysicsExplosionRadiusMin(Integer()); break;
            case "fightDist": draft.SetDefinitionProjectileGunKickAndDistanceFightDistance(Float()); break;
            case "fireDelay": draft.SetDefinitionTimingFireDelay(Milliseconds()); break;
            case "fireRumble": draft.SetDefinitionRumbleFireRumble(NullableText(value)); break;
            case "fireTime": draft.SetVariantFireTime(Milliseconds()); break;
            case "fireType": draft.SetDefinitionFireType(ParseEnum<WeaponFireType>(value, key)); break;
            case "firstRaiseTime": draft.SetVariantFirstRaiseTime(Milliseconds()); break;
            case "flipKillIcon": draft.SetDefinitionTailFlagsFlipKillIcon(Boolean()); break;
            case "freezeMovementWhenFiring": draft.SetDefinitionTailFlagsFreezeMovementWhenFiring(Boolean()); break;
            case "fuseTime": draft.SetDefinitionTimingFuseTime(Milliseconds()); break;
            case "guidedMissileType":
                draft.SetDefinitionProjectileGuidedMissileType(ParseEnum<GuidedMissileType>(value, key));
                break;
            case "gunMaxPitch": draft.SetDefinitionAdsViewAndSpreadGunMaxPitch(Float()); break;
            case "gunMaxYaw": draft.SetDefinitionAdsViewAndSpreadGunMaxYaw(Float()); break;
            case "handModel": draft.SetDefinitionHandModel(Model()); break;
            case "hasDetonator": draft.SetDefinitionTailFlagsHasDetonator(Boolean()); break;
            case "hipGunKickAccel":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickAcceleration(Float());
                break;
            case "hipGunKickPitchMax":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickPitchMax(Float());
                break;
            case "hipGunKickPitchMin":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickPitchMin(Float());
                break;
            case "hipGunKickReducedKickBullets":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickReducedKickBullets(Integer());
                break;
            case "hipGunKickReducedKickPercent":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickReducedKickPercent(Float());
                break;
            case "hipGunKickSpeedDecay":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickSpeedDecay(Float());
                break;
            case "hipGunKickSpeedMax":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickSpeedMax(Float());
                break;
            case "hipGunKickStaticDecay":
                draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickStaticDecay(Float());
                break;
            case "hipGunKickYawMax": draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickYawMax(Float()); break;
            case "hipGunKickYawMin": draft.SetDefinitionProjectileGunKickAndDistanceHipGunKickYawMin(Float()); break;
            case "hipIdleAmount": draft.SetDefinitionAdsViewAndSpreadHipIdleAmount(Float()); break;
            case "hipIdleSpeed": draft.SetDefinitionAdsViewAndSpreadHipIdleSpeed(Float()); break;
            case "hipReticleSidePos": draft.SetDefinitionAdsViewAndSpreadHipReticleSidePosition(Float()); break;
            case "hipSpreadDecayRate": draft.SetDefinitionAdsViewAndSpreadHipSpreadDecayRate(Float()); break;
            case "hipSpreadDuckedDecay": draft.SetDefinitionAdsViewAndSpreadHipSpreadDuckedDecay(Float()); break;
            case "hipSpreadDuckedMax": draft.SetDefinitionAdsViewAndSpreadHipSpreadDuckedMax(Float()); break;
            case "hipSpreadDuckedMin": draft.SetDefinitionAdsViewAndSpreadHipSpreadDuckedMin(Float()); break;
            case "hipSpreadFireAdd": draft.SetDefinitionAdsViewAndSpreadHipSpreadFireAdd(Float()); break;
            case "hipSpreadMax": draft.SetDefinitionAdsViewAndSpreadHipSpreadStandMax(Float()); break;
            case "hipSpreadMoveAdd": draft.SetDefinitionAdsViewAndSpreadHipSpreadMoveAdd(Float()); break;
            case "hipSpreadProneDecay": draft.SetDefinitionAdsViewAndSpreadHipSpreadProneDecay(Float()); break;
            case "hipSpreadProneMax": draft.SetDefinitionAdsViewAndSpreadHipSpreadProneMax(Float()); break;
            case "hipSpreadProneMin": draft.SetDefinitionAdsViewAndSpreadHipSpreadProneMin(Float()); break;
            case "hipSpreadStandMin": draft.SetDefinitionAdsViewAndSpreadHipSpreadStandMin(Float()); break;
            case "hipSpreadTurnAdd": draft.SetDefinitionAdsViewAndSpreadHipSpreadTurnAdd(Float()); break;
            case "hipViewKickCenterSpeed": draft.SetVariantHipViewKickCenterSpeed(Float()); break;
            case "hipViewKickPitchMax":
                draft.SetDefinitionProjectileGunKickAndDistanceHipViewKickPitchMax(Float());
                break;
            case "hipViewKickPitchMin":
                draft.SetDefinitionProjectileGunKickAndDistanceHipViewKickPitchMin(Float());
                break;
            case "hipViewKickYawMax":
                draft.SetDefinitionProjectileGunKickAndDistanceHipViewKickYawMax(Float());
                break;
            case "hipViewKickYawMin":
                draft.SetDefinitionProjectileGunKickAndDistanceHipViewKickYawMin(Float());
                break;
            case "holdButtonToThrow": draft.SetDefinitionTailFlagsHoldButtonToThrow(Boolean()); break;
            case "holdFireTime": draft.SetDefinitionTimingHoldFireTime(Milliseconds()); break;
            case "horizViewJitter": draft.SetDefinitionHintsHorizontalViewJitter(Float()); break;
            case "hudIcon": draft.SetDefinitionIconsHudIcon(Material()); break;
            case "hudIconRatio": draft.SetDefinitionIconsHudIconRatio(ParseEnum<WeaponIconRatio>(value, key)); break;
            case "idleCrouchFactor": draft.SetDefinitionAdsViewAndSpreadIdleCrouchFactor(Float()); break;
            case "idleProneFactor": draft.SetDefinitionAdsViewAndSpreadIdleProneFactor(Float()); break;
            case "impactType": draft.SetVariantImpactType(ParseEnum<WeaponImpactType>(value, key)); break;
            case "inheritsPerks": draft.SetDefinitionTailFlagsInheritsPerks(Boolean()); break;
            case "inventoryType": draft.SetDefinitionInventoryType(ParseEnum<WeaponInventoryType>(value, key)); break;
            case "isRollingGrenade": draft.SetDefinitionTailFlagsIsRollingGrenade(Boolean()); break;
            case "killIcon": draft.SetVariantKillIcon(Material()); break;
            case "killIconRatio":
                draft.SetDefinitionPhysicsKillIconRatio(ParseEnum<WeaponIconRatio>(value, key));
                break;
            case "knifeModel": draft.SetDefinitionKnifeModel(Model()); break;
            case "laserSightDuringNightvision":
                draft.SetDefinitionTailFlagsLaserSightDuringNightvision(Boolean());
                break;
            case "leftArc": draft.SetDefinitionAccuracyLeftArc(Float()); break;
            case "lockonSupported": draft.SetDefinitionTailFlagsLockonSupported(Boolean()); break;
            case "lowAmmoWarningThreshold": draft.SetDefinitionProjectileLowAmmoWarningThreshold(Float()); break;
            case "markableViewmodel": draft.SetDefinitionTailFlagsMarkableViewmodel(Boolean()); break;
            case "maxAmmo": draft.SetDefinitionAmmoMaxAmmo(Integer()); break;
            case "maxDamageRange": draft.SetDefinitionMaxDamageRange(Float()); break;
            case "maxDist": draft.SetDefinitionProjectileGunKickAndDistanceMaxDistance(Float()); break;
            case "maxHorTurnSpeed": draft.SetDefinitionTurnSpeedAndRangeMaxHorizontalTurnSpeed(Float()); break;
            case "maxRange": draft.SetDefinitionTurnSpeedAndRangeMaxRange(Float()); break;
            case "maxSteeringAccel": draft.SetDefinitionProjectileMaxSteeringAcceleration(Float()); break;
            case "maxVertTurnSpeed": draft.SetDefinitionTurnSpeedAndRangeMaxVerticalTurnSpeed(Float()); break;
            case "meleeChargeDelay": draft.SetDefinitionTimingMeleeChargeDelay(Milliseconds()); break;
            case "meleeChargeTime": draft.SetDefinitionTimingMeleeChargeTime(Milliseconds()); break;
            case "meleeDamage": draft.SetDefinitionAmmoMeleeDamage(Integer()); break;
            case "meleeDelay": draft.SetDefinitionTimingMeleeDelay(Milliseconds()); break;
            case "meleeImpactRumble": draft.SetDefinitionRumbleMeleeImpactRumble(NullableText(value)); break;
            case "meleeTime": draft.SetDefinitionTimingMeleeTime(Milliseconds()); break;
            case "minDamage": draft.SetDefinitionMinDamage(Integer()); break;
            case "minDamageRange": draft.SetDefinitionMinDamageRange(Float()); break;
            case "minHorTurnSpeed": draft.SetDefinitionTurnSpeedAndRangeMinHorizontalTurnSpeed(Float()); break;
            case "minPlayerDamage": draft.SetDefinitionMinPlayerDamage(Integer()); break;
            case "minVertTurnSpeed": draft.SetDefinitionTurnSpeedAndRangeMinVerticalTurnSpeed(Float()); break;
            case "missileConeSoundAlias": draft.SetDefinitionMissileConeSoundAlias(NullableText(value)); break;
            case "missileConeSoundAliasAtBase":
                draft.SetDefinitionMissileConeSoundAliasAtBase(NullableText(value));
                break;
            case "missileConeSoundCrossfadeBottomSize":
                draft.SetDefinitionMissileConeSoundCrossfadeBottomSize(Float());
                break;
            case "missileConeSoundCrossfadeEnabled":
                draft.SetDefinitionTailFlagsMissileConeSoundCrossfadeEnabled(Boolean());
                break;
            case "missileConeSoundCrossfadeTopSize":
                draft.SetDefinitionMissileConeSoundCrossfadeTopSize(Float());
                break;
            case "missileConeSoundEnabled": draft.SetDefinitionTailFlagsMissileConeSoundEnabled(Boolean()); break;
            case "missileConeSoundHeight": draft.SetDefinitionMissileConeSoundHeight(Float()); break;
            case "missileConeSoundOriginOffset": draft.SetDefinitionMissileConeSoundOriginOffset(Float()); break;
            case "missileConeSoundPitchAtBottom": draft.SetDefinitionMissileConeSoundPitchAtBottom(Float()); break;
            case "missileConeSoundPitchAtTop": draft.SetDefinitionMissileConeSoundPitchAtTop(Float()); break;
            case "missileConeSoundPitchBottomSize":
                draft.SetDefinitionMissileConeSoundPitchBottomSize(Float());
                break;
            case "missileConeSoundPitchTopSize": draft.SetDefinitionMissileConeSoundPitchTopSize(Float()); break;
            case "missileConeSoundPitchshiftEnabled":
                draft.SetDefinitionTailFlagsMissileConeSoundPitchShiftEnabled(Boolean());
                break;
            case "missileConeSoundRadiusAtBase": draft.SetDefinitionMissileConeSoundRadiusAtBase(Float()); break;
            case "missileConeSoundRadiusAtTop": draft.SetDefinitionMissileConeSoundRadiusAtTop(Float()); break;
            case "missileConeSoundVolumescaleAtCore":
                draft.SetDefinitionMissileConeSoundVolumeScaleAtCore(Float());
                break;
            case "missileConeSoundVolumescaleAtEdge":
                draft.SetDefinitionMissileConeSoundVolumeScaleAtEdge(Float());
                break;
            case "missileConeSoundVolumescaleCoreSize":
                draft.SetDefinitionMissileConeSoundVolumeScaleCoreSize(Float());
                break;
            case "modeName": draft.SetDefinitionModeName(NullableText(value)); break;
            case "motionTracker": draft.SetVariantMotionTracker(Boolean()); break;
            case "moveSpeedScale": draft.SetDefinitionAimMovementTuningMoveSpeedScale(Float()); break;
            case "nightVisionRemoveTime": draft.SetDefinitionTimingNightVisionRemoveTime(Milliseconds()); break;
            case "nightVisionRemoveTimeFadeInStart":
                draft.SetDefinitionTimingNightVisionRemoveTimeFadeInStart(Milliseconds());
                break;
            case "nightVisionRemoveTimePowerDown":
                draft.SetDefinitionTimingNightVisionRemoveTimePowerDown(Milliseconds());
                break;
            case "nightVisionWearTime": draft.SetDefinitionTimingNightVisionWearTime(Milliseconds()); break;
            case "nightVisionWearTimeFadeOutEnd":
                draft.SetDefinitionTimingNightVisionWearTimeFadeOutEnd(Milliseconds());
                break;
            case "nightVisionWearTimePowerUp":
                draft.SetDefinitionTimingNightVisionWearTimePowerUp(Milliseconds());
                break;
            case "noAdsWhenMagEmpty": draft.SetDefinitionTailFlagsNoAdsWhenMagEmpty(Boolean()); break;
            case "noAmmoPickup": draft.SetDefinitionTailFlagsNoAmmoPickup(Boolean()); break;
            case "noDualWield": draft.SetDefinitionTailFlagsNoDualWield(Boolean()); break;
            case "noPartialReload": draft.SetDefinitionTailFlagsNoPartialReload(Boolean()); break;
            case "offhandClass": draft.SetDefinitionOffhandClass(ParseEnum<OffhandClass>(value, key)); break;
            case "offhandHoldIsCancelable": draft.SetDefinitionTailFlagsOffhandHoldIsCancelable(Boolean()); break;
            case "penetrateMultiplier": draft.SetVariantPenetrateMultiplier(Float()); break;
            case "penetrateType": draft.SetDefinitionPenetrateType(ParseEnum<PenetrateType>(value, key)); break;
            case "physCollmap":
                draft.SetDefinitionPhysCollmap(ResolveAsset<PhysCollmapAsset>(value, key, resolve, XAssetType.PhysCollmap));
                draft.SetDefinitionPhysCollmapName(NullableText(value));
                break;
            case "pickupIcon": draft.SetDefinitionIconsPickupIcon(Material()); break;
            case "pickupIconRatio":
                draft.SetDefinitionIconsPickupIconRatio(ParseEnum<WeaponIconRatio>(value, key));
                break;
            case "pitchConvergenceTime": draft.SetDefinitionTurnSpeedAndRangePitchConvergenceTime(Float()); break;
            case "playerAnimType": draft.SetDefinitionPlayerAnimType(ParseEnumIndex(value, key, 18)); break;
            case "playerDamage": draft.SetDefinitionAmmoPlayerDamage(Integer()); break;
            case "playerPositionDist": draft.SetDefinitionTurnSpeedAndRangePlayerPositionDistance(Float()); break;
            case "playerSpread": draft.SetDefinitionAccuracyPlayerSpread(Float()); break;
            case "posMoveRate": draft.SetDefinitionPositionalMovementPositionMoveRate(Float()); break;
            case "posProneMoveRate": draft.SetDefinitionPositionalMovementPositionProneMoveRate(Float()); break;
            case "posProneRotRate": draft.SetDefinitionPositionalMovementPositionProneRotationRate(Float()); break;
            case "posRotRate": draft.SetDefinitionPositionalMovementPositionRotationRate(Float()); break;
            case "projBeaconEffect": draft.SetDefinitionProjectileBeaconEffect(Effect()); break;
            case "projDudEffect": draft.SetDefinitionProjectileDudEffect(Effect()); break;
            case "projDudSound": draft.SetDefinitionProjectileDudSound(NullableText(value)); break;
            case "projExplosionEffect": draft.SetDefinitionProjectileExplosionEffect(Effect()); break;
            case "projExplosionEffectForceNormalUp":
                draft.SetDefinitionTailFlagsProjectileExplosionEffectForceNormalUp(Boolean());
                break;
            case "projExplosionSound": draft.SetDefinitionProjectileExplosionSound(NullableText(value)); break;
            case "projExplosionType":
                draft.SetDefinitionProjectileExplosion(ParseEnum<WeaponProjectileExplosion>(value, key));
                break;
            case "projIgnitionDelay": draft.SetDefinitionProjectileIgnitionDelay(Integer()); break;
            case "projIgnitionEffect": draft.SetDefinitionProjectileIgnitionEffect(Effect()); break;
            case "projIgnitionSound": draft.SetDefinitionProjectileIgnitionSound(NullableText(value)); break;
            case "projImpactExplode": draft.SetDefinitionTailFlagsProjectileImpactExplode(Boolean()); break;
            case "projTrailEffect": draft.SetDefinitionProjectileTrailEffect(Effect()); break;
            case "projectileActivateDist": draft.SetDefinitionPhysicsProjectileActivateDistance(Integer()); break;
            case "projectileBlue":
                draft.SetDefinitionProjectileProjectileColor(
                    draft.Definition!.Projectile.ProjectileColor with { Z = Float() });
                break;
            case "projectileCurvature": draft.SetDefinitionPhysicsProjectileCurvature(Float()); break;
            case "projectileGreen":
                draft.SetDefinitionProjectileProjectileColor(
                    draft.Definition!.Projectile.ProjectileColor with { Y = Float() });
                break;
            case "projectileLifetime":
                draft.SetDefinitionPhysicsProjectileLifetime(ParseIntegerAsFloat(value, key));
                break;
            case "projectileModel": draft.SetDefinitionProjectileModel(Model()); break;
            case "projectileRed":
                draft.SetDefinitionProjectileProjectileColor(
                    draft.Definition!.Projectile.ProjectileColor with { X = Float() });
                break;
            case "projectileSpeed": draft.SetDefinitionPhysicsProjectileSpeed(Integer()); break;
            case "projectileSpeedForward": draft.SetDefinitionPhysicsProjectileSpeedForward(Integer()); break;
            case "projectileSpeedUp": draft.SetDefinitionPhysicsProjectileSpeedUp(Integer()); break;
            case "proneMoveF":
                draft.SetDefinitionViewMovementProneMove(
                    draft.Definition!.ViewMovement.ProneMove with { X = Float() });
                break;
            case "proneMoveMinSpeed": draft.SetDefinitionPositionalMovementProneMoveMinSpeed(Float()); break;
            case "proneMoveR":
                draft.SetDefinitionViewMovementProneMove(
                    draft.Definition!.ViewMovement.ProneMove with { Y = Float() });
                break;
            case "proneMoveU":
                draft.SetDefinitionViewMovementProneMove(
                    draft.Definition!.ViewMovement.ProneMove with { Z = Float() });
                break;
            case "proneOfsF":
                draft.SetDefinitionViewMovementProneOffset(
                    draft.Definition!.ViewMovement.ProneOffset with { X = Float() });
                break;
            case "proneOfsR":
                draft.SetDefinitionViewMovementProneOffset(
                    draft.Definition!.ViewMovement.ProneOffset with { Y = Float() });
                break;
            case "proneOfsU":
                draft.SetDefinitionViewMovementProneOffset(
                    draft.Definition!.ViewMovement.ProneOffset with { Z = Float() });
                break;
            case "proneRotMinSpeed": draft.SetDefinitionPositionalMovementProneRotationMinSpeed(Float()); break;
            case "proneRotP":
                draft.SetDefinitionViewMovementProneRotation(
                    draft.Definition!.ViewMovement.ProneRotation with { X = Float() });
                break;
            case "proneRotR":
                draft.SetDefinitionViewMovementProneRotation(
                    draft.Definition!.ViewMovement.ProneRotation with { Z = Float() });
                break;
            case "proneRotY":
                draft.SetDefinitionViewMovementProneRotation(
                    draft.Definition!.ViewMovement.ProneRotation with { Y = Float() });
                break;
            case "quickDropTime": draft.SetDefinitionTimingQuickDropTime(Milliseconds()); break;
            case "quickRaiseTime": draft.SetDefinitionTimingQuickRaiseTime(Milliseconds()); break;
            case "raiseTime": draft.SetDefinitionTimingRaiseTime(Milliseconds()); break;
            case "rechamberBoltTime": draft.SetDefinitionTimingRechamberBoltTime(Milliseconds()); break;
            case "rechamberTime": draft.SetDefinitionTimingRechamberTime(Milliseconds()); break;
            case "rechamberTimeOneHanded": draft.SetDefinitionTimingRechamberTimeOneHanded(Milliseconds()); break;
            case "rechamberWhileAds": draft.SetDefinitionTailFlagsRechamberWhileAds(Boolean()); break;
            case "reloadAddTime": draft.SetDefinitionTimingReloadAddTime(Milliseconds()); break;
            case "reloadAmmoAdd": draft.SetDefinitionPhysicsReloadAmmoAdd(Integer()); break;
            case "reloadEmptyTime": draft.SetDefinitionTimingReloadEmptyTime(Milliseconds()); break;
            case "reloadEndTime": draft.SetDefinitionTimingReloadEndTime(Milliseconds()); break;
            case "reloadShowRocketTime": draft.SetDefinitionTimingReloadShowRocketTime(Milliseconds()); break;
            case "reloadStartAdd": draft.SetDefinitionPhysicsReloadStartAdd(Integer()); break;
            case "reloadStartAddTime": draft.SetDefinitionTimingReloadStartAddTime(Milliseconds()); break;
            case "reloadStartTime": draft.SetDefinitionTimingReloadStartTime(Milliseconds()); break;
            case "reloadTime": draft.SetDefinitionTimingReloadTime(Milliseconds()); break;
            case "requireLockonToFire": draft.SetDefinitionTailFlagsRequireLockonToFire(Boolean()); break;
            case "reticleCenter": draft.SetDefinitionReticleCenterMaterial(Material()); break;
            case "reticleCenterSize": draft.SetDefinitionReticleCenterSize(Integer()); break;
            case "reticleMinOfs": draft.SetDefinitionReticleMinOffset(Integer()); break;
            case "reticleSide": draft.SetDefinitionReticleSideMaterial(Material()); break;
            case "reticleSideSize": draft.SetDefinitionReticleSideSize(Integer()); break;
            case "ricochetChance": draft.SetDefinitionProjectileRicochetChance(Float()); break;
            case "rifleBullet": draft.SetDefinitionTailFlagsRifleBullet(Boolean()); break;
            case "rightArc": draft.SetDefinitionAccuracyRightArc(Float()); break;
            case "rocketModel": draft.SetDefinitionRocketModel(Model()); break;
            case "rotate": draft.SetDefinitionTailFlagsRotate(Boolean()); break;
            case "scanAccel": draft.SetDefinitionHintsScanAcceleration(Float()); break;
            case "scanPauseTime": draft.SetDefinitionHintsScanPauseTime(Milliseconds()); break;
            case "scanSpeed": draft.SetDefinitionHintsScanSpeed(Float()); break;
            case "script": draft.SetDefinitionScriptName(NullableText(value)); break;
            case "segmentedReload": draft.SetDefinitionTailFlagsSegmentedReload(Boolean()); break;
            case "shareAmmo": draft.SetDefinitionTailFlagsSharedAmmo(Boolean()); break;
            case "sharedAmmoCap": draft.SetDefinitionAmmoSharedAmmoCap(Integer()); break;
            case "sharedAmmoCapName": draft.SetDefinitionAmmoSharedAmmoCapName(NullableText(value)); break;
            case "shotCount": draft.SetDefinitionAmmoShotCount(Integer()); break;
            case "silenced": draft.SetDefinitionTailFlagsSilenced(Boolean()); break;
            case "sprintDurationScale": draft.SetDefinitionAimMovementTuningSprintDurationScale(Float()); break;
            case "sprintInTime": draft.SetDefinitionTimingSprintInTime(Milliseconds()); break;
            case "sprintLoopTime": draft.SetDefinitionTimingSprintLoopTime(Milliseconds()); break;
            case "sprintOutTime": draft.SetDefinitionTimingSprintOutTime(Milliseconds()); break;
            case "stance": draft.SetDefinitionStance(ParseEnum<WeaponStance>(value, key)); break;
            case "standMoveF":
                draft.SetDefinitionViewMovementStandMove(
                    draft.Definition!.ViewMovement.StandMove with { X = Float() });
                break;
            case "standMoveMinSpeed": draft.SetDefinitionPositionalMovementStandMoveMinSpeed(Float()); break;
            case "standMoveR":
                draft.SetDefinitionViewMovementStandMove(
                    draft.Definition!.ViewMovement.StandMove with { Y = Float() });
                break;
            case "standMoveU":
                draft.SetDefinitionViewMovementStandMove(
                    draft.Definition!.ViewMovement.StandMove with { Z = Float() });
                break;
            case "standRotMinSpeed": draft.SetDefinitionPositionalMovementStandRotationMinSpeed(Float()); break;
            case "standRotP":
                draft.SetDefinitionViewMovementStandRotation(
                    draft.Definition!.ViewMovement.StandRotation with { X = Float() });
                break;
            case "standRotR":
                draft.SetDefinitionViewMovementStandRotation(
                    draft.Definition!.ViewMovement.StandRotation with { Z = Float() });
                break;
            case "standRotY":
                draft.SetDefinitionViewMovementStandRotation(
                    draft.Definition!.ViewMovement.StandRotation with { Y = Float() });
                break;
            case "startAmmo": draft.SetDefinitionIconsStartAmmo(Integer()); break;
            case "stickToPlayers": draft.SetDefinitionTailFlagsStickToPlayers(Boolean()); break;
            case "stickiness":
                draft.SetDefinitionProjectileStickiness(ParseEnum<WeaponStickiness>(value, key));
                break;
            case "strafeMoveF":
                draft.SetDefinitionViewMovementStrafeMove(
                    draft.Definition!.ViewMovement.StrafeMove with { X = Float() });
                break;
            case "strafeMoveR":
                draft.SetDefinitionViewMovementStrafeMove(
                    draft.Definition!.ViewMovement.StrafeMove with { Y = Float() });
                break;
            case "strafeMoveU":
                draft.SetDefinitionViewMovementStrafeMove(
                    draft.Definition!.ViewMovement.StrafeMove with { Z = Float() });
                break;
            case "strafeRotP":
                draft.SetDefinitionViewMovementStrafeRotation(
                    draft.Definition!.ViewMovement.StrafeRotation with { X = Float() });
                break;
            case "strafeRotR":
                draft.SetDefinitionViewMovementStrafeRotation(
                    draft.Definition!.ViewMovement.StrafeRotation with { Z = Float() });
                break;
            case "strafeRotY":
                draft.SetDefinitionViewMovementStrafeRotation(
                    draft.Definition!.ViewMovement.StrafeRotation with { Y = Float() });
                break;
            case "stunnedTimeBegin": draft.SetDefinitionTimingStunnedTimeBegin(Milliseconds()); break;
            case "stunnedTimeEnd": draft.SetDefinitionTimingStunnedTimeEnd(Milliseconds()); break;
            case "stunnedTimeLoop": draft.SetDefinitionTimingStunnedTimeLoop(Milliseconds()); break;
            case "suppressAmmoReserveDisplay":
                draft.SetDefinitionTailFlagsSuppressAmmoReserveDisplay(Boolean());
                break;
            case "suppressionTime": draft.SetDefinitionTurnSpeedAndRangeSuppressionTime(Float()); break;
            case "swayHorizScale": draft.SetDefinitionAdsViewAndSpreadSwayHorizontalScale(Float()); break;
            case "swayLerpSpeed": draft.SetDefinitionAdsViewAndSpreadSwayLerpSpeed(Float()); break;
            case "swayMaxAngle": draft.SetDefinitionAdsViewAndSpreadSwayMaxAngle(Float()); break;
            case "swayPitchScale": draft.SetDefinitionAdsViewAndSpreadSwayPitchScale(Float()); break;
            case "swayShellShockScale": draft.SetDefinitionAdsViewAndSpreadSwayShellShockScale(Float()); break;
            case "swayVertScale": draft.SetDefinitionAdsViewAndSpreadSwayVerticalScale(Float()); break;
            case "swayYawScale": draft.SetDefinitionAdsViewAndSpreadSwayYawScale(Float()); break;
            case "thermalScope": draft.SetDefinitionTailFlagsThermalScope(Boolean()); break;
            case "timeToAccelerate":
                draft.SetDefinitionPhysicsTimeToAccelerate(ParseIntegerAsFloat(value, key));
                break;
            case "timedDetonation": draft.SetDefinitionTailFlagsTimedDetonation(Boolean()); break;
            case "topArc": draft.SetDefinitionAccuracyTopArc(Float()); break;
            case "tracerType":
                draft.SetDefinitionTracer(ResolveAsset<TracerDefAsset>(value, key, resolve, XAssetType.Tracer));
                break;
            case "turretBarrelSpinDownTime": draft.SetDefinitionTurretBarrelSpinDownTime(Float()); break;
            case "turretBarrelSpinEnabled": draft.SetDefinitionTailFlagsTurretBarrelSpinEnabled(Boolean()); break;
            case "turretBarrelSpinMaxSnd": draft.SetDefinitionTurretBarrelSpinMaxSound(NullableText(value)); break;
            case "turretBarrelSpinRumble": draft.SetDefinitionTurretBarrelSpinRumble(NullableText(value)); break;
            case "turretBarrelSpinSpeed": draft.SetDefinitionTurretBarrelSpinSpeed(Float()); break;
            case "turretBarrelSpinUpTime": draft.SetDefinitionTurretBarrelSpinUpTime(Float()); break;
            case "turretOverheatDownRate": draft.SetDefinitionTurretOverheatDownRate(Float()); break;
            case "turretOverheatEffect": draft.SetDefinitionTurretOverheatEffect(Effect()); break;
            case "turretOverheatPenalty": draft.SetDefinitionTurretOverheatPenalty(Float()); break;
            case "turretOverheatSound": draft.SetDefinitionTurretOverheatSound(NullableText(value)); break;
            case "turretOverheatUpRate": draft.SetDefinitionTurretOverheatUpRate(Float()); break;
            case "turretScopeZoomMax": draft.SetDefinitionTurretScopeZoomMax(Float()); break;
            case "turretScopeZoomMin": draft.SetDefinitionTurretScopeZoomMin(Float()); break;
            case "turretScopeZoomRate": draft.SetDefinitionTurretScopeZoomRate(Float()); break;
            case "useHintString": draft.SetDefinitionHintsUseHintString(NullableText(value)); break;
            case "vertViewJitter": draft.SetDefinitionHintsVerticalViewJitter(Float()); break;
            case "viewFlashEffect": draft.SetDefinitionFlashEffectsView(Effect()); break;
            case "viewLastShotEjectEffect": draft.SetDefinitionShellEjectEffectsViewLastShot(Effect()); break;
            case "viewShellEjectEffect": draft.SetDefinitionShellEjectEffectsView(Effect()); break;
            case "weaponClass": draft.SetDefinitionWeaponClass(ParseEnum<WeaponClass>(value, key)); break;
            case "weaponType": draft.SetDefinitionWeaponType(ParseEnum<WeaponType>(value, key)); break;
            case "worldClipModel": draft.SetDefinitionWorldClipModel(Model()); break;
            case "worldFlashEffect": draft.SetDefinitionFlashEffectsWorld(Effect()); break;
            case "worldKnifeModel": draft.SetDefinitionWorldKnifeModel(Model()); break;
            case "worldLastShotEjectEffect": draft.SetDefinitionShellEjectEffectsWorldLastShot(Effect()); break;
            case "worldShellEjectEffect": draft.SetDefinitionShellEjectEffectsWorld(Effect()); break;
            case "yawConvergenceTime": draft.SetDefinitionTurnSpeedAndRangeYawConvergenceTime(Float()); break;
            default:
                return false;
        }

        return true;
    }

    private static string? NullableText(string value) =>
        value.Length == 0 ? null : value;

    private static int ParseInt(string value, string key) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : throw new InvalidDataException($"Weapon field '{key}' requires an integer.");

    private static float ParseFloat(string value, string key)
    {
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out float parsed) || !float.IsFinite(parsed))
            throw new InvalidDataException($"Weapon field '{key}' requires a finite number.");
        return parsed;
    }

    private static int ParseMilliseconds(string value, string key)
    {
        double milliseconds = (double)ParseFloat(value, key) * 1000.0;
        if (milliseconds < 0 || milliseconds > int.MaxValue)
            throw new InvalidDataException($"Weapon field '{key}' is outside the millisecond range.");
        return checked((int)Math.Round(milliseconds, MidpointRounding.AwayFromZero));
    }

    private static int ParseIntegerAsFloat(string value, string key)
    {
        float parsed = ParseFloat(value, key);
        if ((double)parsed < int.MinValue || (double)parsed > int.MaxValue ||
            parsed != MathF.Truncate(parsed))
            throw new InvalidDataException($"Weapon field '{key}' requires an integer value.");
        return checked((int)parsed);
    }

    private static float ParseFloatBits(string value, string key)
    {
        float parsed = BitConverter.Int32BitsToSingle(ParseInt(value, key));
        if (!float.IsFinite(parsed))
            throw new InvalidDataException($"Weapon field '{key}' has non-finite float bits.");
        return parsed;
    }

    private static byte ParseBoolean(string value, string key) => value switch
    {
        "0" => 0,
        "1" => 1,
        _ => throw new InvalidDataException($"Weapon field '{key}' requires 0 or 1.")
    };

    private static int ParseEnumIndex(string value, string key, int count)
    {
        int index = ParseInt(value, key);
        if ((uint)index >= (uint)count)
            throw new InvalidDataException($"Weapon field '{key}' has an unknown enum value.");
        return index;
    }

    private static TEnum ParseEnum<TEnum>(string value, string key)
        where TEnum : struct, Enum
    {
        int index = ParseInt(value, key);
        if (!Enum.IsDefined(typeof(TEnum), index))
            throw new InvalidDataException($"Weapon field '{key}' has an unknown enum value.");
        return (TEnum)Enum.ToObject(typeof(TEnum), index);
    }

    private static TAsset? ResolveAsset<TAsset>(
        string value, string key, Func<XAssetType, string, BaseAsset?> resolve, XAssetType type)
        where TAsset : BaseAsset
    {
        if (value.Length == 0)
            return null;
        if (resolve(type, value) is not TAsset asset)
            throw new InvalidDataException(
                $"Weapon field '{key}' references missing or unresolved {type} '{value}'.");
        return asset;
    }
}
