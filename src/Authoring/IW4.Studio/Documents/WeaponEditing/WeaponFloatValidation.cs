using IW4.Game.Assets.Weapon;
using IW4.Game.Math;

namespace IW4.Studio.Documents;

internal readonly struct WeaponFloatValidation
{
    // Imports report every non-finite component. Edits carry no path and may retain the original bits.
    private readonly (List<AssetValidationIssue> Issues, string Path)? _report;

    private WeaponFloatValidation(List<AssetValidationIssue> issues, string path) => _report = (issues, path);

    internal static void Append(List<AssetValidationIssue> issues, WeaponVariantDef variant)
    {
        new WeaponFloatValidation(issues, "weapon.variant").Check(variant, variant);
        if (variant.Definition is { } definition)
            new WeaponFloatValidation(issues, "weapon.definition").Check(definition, definition);
    }

    internal static void Ensure(WeaponVariantDef previous, WeaponVariantDef value)
    {
        if (previous.Definition is { } oldDefinition && value.Definition is { } definition)
            Ensure(oldDefinition, definition);
        default(WeaponFloatValidation).Check(previous, value);
    }

    internal static void Ensure(WeaponDef previous, WeaponDef value) =>
        default(WeaponFloatValidation).Check(previous, value);

    private WeaponFloatValidation Field(string name) =>
        _report is { } report ? new(report.Issues, $"{report.Path}.{name}") : default;

    private WeaponFloatValidation Index(int index) =>
        _report is { } report ? new(report.Issues, $"{report.Path}[{index}]") : default;

    private void Check(WeaponAccuracyFields previous, WeaponAccuracyFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("originalAiVsAiGraphKnots").Check(previous.OriginalAiVsAiGraphKnots, value.OriginalAiVsAiGraphKnots);
        Field("originalAiVsPlayerGraphKnots").Check(previous.OriginalAiVsPlayerGraphKnots, value.OriginalAiVsPlayerGraphKnots);
        Field("leftArc").Check(previous.LeftArc, value.LeftArc);
        Field("rightArc").Check(previous.RightArc, value.RightArc);
        Field("topArc").Check(previous.TopArc, value.TopArc);
        Field("bottomArc").Check(previous.BottomArc, value.BottomArc);
        Field("accuracy").Check(previous.Accuracy, value.Accuracy);
        Field("aiSpread").Check(previous.AiSpread, value.AiSpread);
        Field("playerSpread").Check(previous.PlayerSpread, value.PlayerSpread);
    }

    private void Check(WeaponAdsViewAndSpreadFields previous, WeaponAdsViewAndSpreadFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("adsBobFactor").Check(previous.AdsBobFactor, value.AdsBobFactor);
        Field("adsViewBobMultiplier").Check(previous.AdsViewBobMultiplier, value.AdsViewBobMultiplier);
        Field("hipSpreadStandMin").Check(previous.HipSpreadStandMin, value.HipSpreadStandMin);
        Field("hipSpreadDuckedMin").Check(previous.HipSpreadDuckedMin, value.HipSpreadDuckedMin);
        Field("hipSpreadProneMin").Check(previous.HipSpreadProneMin, value.HipSpreadProneMin);
        Field("hipSpreadStandMax").Check(previous.HipSpreadStandMax, value.HipSpreadStandMax);
        Field("hipSpreadDuckedMax").Check(previous.HipSpreadDuckedMax, value.HipSpreadDuckedMax);
        Field("hipSpreadProneMax").Check(previous.HipSpreadProneMax, value.HipSpreadProneMax);
        Field("hipSpreadDecayRate").Check(previous.HipSpreadDecayRate, value.HipSpreadDecayRate);
        Field("hipSpreadFireAdd").Check(previous.HipSpreadFireAdd, value.HipSpreadFireAdd);
        Field("hipSpreadTurnAdd").Check(previous.HipSpreadTurnAdd, value.HipSpreadTurnAdd);
        Field("hipSpreadMoveAdd").Check(previous.HipSpreadMoveAdd, value.HipSpreadMoveAdd);
        Field("hipSpreadDuckedDecay").Check(previous.HipSpreadDuckedDecay, value.HipSpreadDuckedDecay);
        Field("hipSpreadProneDecay").Check(previous.HipSpreadProneDecay, value.HipSpreadProneDecay);
        Field("hipReticleSidePosition").Check(previous.HipReticleSidePosition, value.HipReticleSidePosition);
        Field("adsIdleAmount").Check(previous.AdsIdleAmount, value.AdsIdleAmount);
        Field("hipIdleAmount").Check(previous.HipIdleAmount, value.HipIdleAmount);
        Field("adsIdleSpeed").Check(previous.AdsIdleSpeed, value.AdsIdleSpeed);
        Field("hipIdleSpeed").Check(previous.HipIdleSpeed, value.HipIdleSpeed);
        Field("idleCrouchFactor").Check(previous.IdleCrouchFactor, value.IdleCrouchFactor);
        Field("idleProneFactor").Check(previous.IdleProneFactor, value.IdleProneFactor);
        Field("gunMaxPitch").Check(previous.GunMaxPitch, value.GunMaxPitch);
        Field("gunMaxYaw").Check(previous.GunMaxYaw, value.GunMaxYaw);
        Field("swayMaxAngle").Check(previous.SwayMaxAngle, value.SwayMaxAngle);
        Field("swayLerpSpeed").Check(previous.SwayLerpSpeed, value.SwayLerpSpeed);
        Field("swayPitchScale").Check(previous.SwayPitchScale, value.SwayPitchScale);
        Field("swayYawScale").Check(previous.SwayYawScale, value.SwayYawScale);
        Field("swayHorizontalScale").Check(previous.SwayHorizontalScale, value.SwayHorizontalScale);
        Field("swayVerticalScale").Check(previous.SwayVerticalScale, value.SwayVerticalScale);
        Field("swayShellShockScale").Check(previous.SwayShellShockScale, value.SwayShellShockScale);
        Field("adsSwayMaxAngle").Check(previous.AdsSwayMaxAngle, value.AdsSwayMaxAngle);
        Field("adsSwayLerpSpeed").Check(previous.AdsSwayLerpSpeed, value.AdsSwayLerpSpeed);
        Field("adsSwayPitchScale").Check(previous.AdsSwayPitchScale, value.AdsSwayPitchScale);
        Field("adsSwayYawScale").Check(previous.AdsSwayYawScale, value.AdsSwayYawScale);
        Field("adsSwayHorizontalScale").Check(previous.AdsSwayHorizontalScale, value.AdsSwayHorizontalScale);
        Field("adsSwayVerticalScale").Check(previous.AdsSwayVerticalScale, value.AdsSwayVerticalScale);
        Field("adsViewErrorMin").Check(previous.AdsViewErrorMin, value.AdsViewErrorMin);
        Field("adsViewErrorMax").Check(previous.AdsViewErrorMax, value.AdsViewErrorMax);
    }

    private void Check(WeaponAimMovementTuningFields previous, WeaponAimMovementTuningFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("autoAimRange").Check(previous.AutoAimRange, value.AutoAimRange);
        Field("aimAssistRange").Check(previous.AimAssistRange, value.AimAssistRange);
        Field("aimAssistRangeAds").Check(previous.AimAssistRangeAds, value.AimAssistRangeAds);
        Field("aimPadding").Check(previous.AimPadding, value.AimPadding);
        Field("enemyCrosshairRange").Check(previous.EnemyCrosshairRange, value.EnemyCrosshairRange);
        Field("moveSpeedScale").Check(previous.MoveSpeedScale, value.MoveSpeedScale);
        Field("adsMoveSpeedScale").Check(previous.AdsMoveSpeedScale, value.AdsMoveSpeedScale);
        Field("sprintDurationScale").Check(previous.SprintDurationScale, value.SprintDurationScale);
        Field("adsZoomInFraction").Check(previous.AdsZoomInFraction, value.AdsZoomInFraction);
        Field("adsZoomOutFraction").Check(previous.AdsZoomOutFraction, value.AdsZoomOutFraction);
    }

    private void Check(WeaponDef previous, WeaponDef value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("viewMovement").Check(previous.ViewMovement, value.ViewMovement);
        Field("positionalMovement").Check(previous.PositionalMovement, value.PositionalMovement);
        Field("aimMovementTuning").Check(previous.AimMovementTuning, value.AimMovementTuning);
        Field("adsViewAndSpread").Check(previous.AdsViewAndSpread, value.AdsViewAndSpread);
        Field("overlay").Check(previous.Overlay, value.Overlay);
        Field("physics").Check(previous.Physics, value.Physics);
        Field("projectile").Check(previous.Projectile, value.Projectile);
        Field("accuracy").Check(previous.Accuracy, value.Accuracy);
        Field("turnSpeedAndRange").Check(previous.TurnSpeedAndRange, value.TurnSpeedAndRange);
        Field("hints").Check(previous.Hints, value.Hints);
        Field("adsTransitionInRate").Check(previous.AdsTransitionInRate, value.AdsTransitionInRate);
        Field("adsTransitionOutRate").Check(previous.AdsTransitionOutRate, value.AdsTransitionOutRate);
        Field("maxDamageRange").Check(previous.MaxDamageRange, value.MaxDamageRange);
        Field("minDamageRange").Check(previous.MinDamageRange, value.MinDamageRange);
        Field("destabilizationRateTime").Check(previous.DestabilizationRateTime, value.DestabilizationRateTime);
        Field("destabilizationCurvatureMax").Check(previous.DestabilizationCurvatureMax, value.DestabilizationCurvatureMax);
        Field("locationDamageMultipliers").Check(previous.LocationDamageMultipliers, value.LocationDamageMultipliers);
        Field("turretScopeZoomRate").Check(previous.TurretScopeZoomRate, value.TurretScopeZoomRate);
        Field("turretScopeZoomMin").Check(previous.TurretScopeZoomMin, value.TurretScopeZoomMin);
        Field("turretScopeZoomMax").Check(previous.TurretScopeZoomMax, value.TurretScopeZoomMax);
        Field("turretOverheatUpRate").Check(previous.TurretOverheatUpRate, value.TurretOverheatUpRate);
        Field("turretOverheatDownRate").Check(previous.TurretOverheatDownRate, value.TurretOverheatDownRate);
        Field("turretOverheatPenalty").Check(previous.TurretOverheatPenalty, value.TurretOverheatPenalty);
        Field("turret").Check(previous.Turret, value.Turret);
        Field("missileConeSound").Check(previous.MissileConeSound, value.MissileConeSound);
    }

    private void Check(WeaponGunKickAndDistanceFields previous, WeaponGunKickAndDistanceFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("adsGunKickReducedKickPercent").Check(previous.AdsGunKickReducedKickPercent, value.AdsGunKickReducedKickPercent);
        Field("adsGunKickPitchMin").Check(previous.AdsGunKickPitchMin, value.AdsGunKickPitchMin);
        Field("adsGunKickPitchMax").Check(previous.AdsGunKickPitchMax, value.AdsGunKickPitchMax);
        Field("adsGunKickYawMin").Check(previous.AdsGunKickYawMin, value.AdsGunKickYawMin);
        Field("adsGunKickYawMax").Check(previous.AdsGunKickYawMax, value.AdsGunKickYawMax);
        Field("adsGunKickAcceleration").Check(previous.AdsGunKickAcceleration, value.AdsGunKickAcceleration);
        Field("adsGunKickSpeedMax").Check(previous.AdsGunKickSpeedMax, value.AdsGunKickSpeedMax);
        Field("adsGunKickSpeedDecay").Check(previous.AdsGunKickSpeedDecay, value.AdsGunKickSpeedDecay);
        Field("adsGunKickStaticDecay").Check(previous.AdsGunKickStaticDecay, value.AdsGunKickStaticDecay);
        Field("adsViewKickPitchMin").Check(previous.AdsViewKickPitchMin, value.AdsViewKickPitchMin);
        Field("adsViewKickPitchMax").Check(previous.AdsViewKickPitchMax, value.AdsViewKickPitchMax);
        Field("adsViewKickYawMin").Check(previous.AdsViewKickYawMin, value.AdsViewKickYawMin);
        Field("adsViewKickYawMax").Check(previous.AdsViewKickYawMax, value.AdsViewKickYawMax);
        Field("adsViewScatterMin").Check(previous.AdsViewScatterMin, value.AdsViewScatterMin);
        Field("adsViewScatterMax").Check(previous.AdsViewScatterMax, value.AdsViewScatterMax);
        Field("adsSpread").Check(previous.AdsSpread, value.AdsSpread);
        Field("hipGunKickReducedKickPercent").Check(previous.HipGunKickReducedKickPercent, value.HipGunKickReducedKickPercent);
        Field("hipGunKickPitchMin").Check(previous.HipGunKickPitchMin, value.HipGunKickPitchMin);
        Field("hipGunKickPitchMax").Check(previous.HipGunKickPitchMax, value.HipGunKickPitchMax);
        Field("hipGunKickYawMin").Check(previous.HipGunKickYawMin, value.HipGunKickYawMin);
        Field("hipGunKickYawMax").Check(previous.HipGunKickYawMax, value.HipGunKickYawMax);
        Field("hipGunKickAcceleration").Check(previous.HipGunKickAcceleration, value.HipGunKickAcceleration);
        Field("hipGunKickSpeedMax").Check(previous.HipGunKickSpeedMax, value.HipGunKickSpeedMax);
        Field("hipGunKickSpeedDecay").Check(previous.HipGunKickSpeedDecay, value.HipGunKickSpeedDecay);
        Field("hipGunKickStaticDecay").Check(previous.HipGunKickStaticDecay, value.HipGunKickStaticDecay);
        Field("hipViewKickPitchMin").Check(previous.HipViewKickPitchMin, value.HipViewKickPitchMin);
        Field("hipViewKickPitchMax").Check(previous.HipViewKickPitchMax, value.HipViewKickPitchMax);
        Field("hipViewKickYawMin").Check(previous.HipViewKickYawMin, value.HipViewKickYawMin);
        Field("hipViewKickYawMax").Check(previous.HipViewKickYawMax, value.HipViewKickYawMax);
        Field("hipViewScatterMin").Check(previous.HipViewScatterMin, value.HipViewScatterMin);
        Field("hipViewScatterMax").Check(previous.HipViewScatterMax, value.HipViewScatterMax);
        Field("fightDistance").Check(previous.FightDistance, value.FightDistance);
        Field("maxDistance").Check(previous.MaxDistance, value.MaxDistance);
    }

    private void Check(WeaponHintFields previous, WeaponHintFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("horizontalViewJitter").Check(previous.HorizontalViewJitter, value.HorizontalViewJitter);
        Field("verticalViewJitter").Check(previous.VerticalViewJitter, value.VerticalViewJitter);
        Field("scanSpeed").Check(previous.ScanSpeed, value.ScanSpeed);
        Field("scanAcceleration").Check(previous.ScanAcceleration, value.ScanAcceleration);
    }

    private void Check(WeaponMissileConeSoundFields previous, WeaponMissileConeSoundFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("radiusAtTop").Check(previous.RadiusAtTop, value.RadiusAtTop);
        Field("radiusAtBase").Check(previous.RadiusAtBase, value.RadiusAtBase);
        Field("height").Check(previous.Height, value.Height);
        Field("originOffset").Check(previous.OriginOffset, value.OriginOffset);
        Field("volumeScaleAtCore").Check(previous.VolumeScaleAtCore, value.VolumeScaleAtCore);
        Field("volumeScaleAtEdge").Check(previous.VolumeScaleAtEdge, value.VolumeScaleAtEdge);
        Field("volumeScaleCoreSize").Check(previous.VolumeScaleCoreSize, value.VolumeScaleCoreSize);
        Field("pitchAtTop").Check(previous.PitchAtTop, value.PitchAtTop);
        Field("pitchAtBottom").Check(previous.PitchAtBottom, value.PitchAtBottom);
        Field("pitchTopSize").Check(previous.PitchTopSize, value.PitchTopSize);
        Field("pitchBottomSize").Check(previous.PitchBottomSize, value.PitchBottomSize);
        Field("crossfadeTopSize").Check(previous.CrossfadeTopSize, value.CrossfadeTopSize);
        Field("crossfadeBottomSize").Check(previous.CrossfadeBottomSize, value.CrossfadeBottomSize);
    }

    private void Check(WeaponPhysicsFields previous, WeaponPhysicsFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("dualWieldViewModelOffset").Check(previous.DualWieldViewModelOffset, value.DualWieldViewModelOffset);
        Field("ammoDropClipPercentMin").Check(previous.AmmoDropClipPercentMin, value.AmmoDropClipPercentMin);
        Field("ammoDropClipPercentMax").Check(previous.AmmoDropClipPercentMax, value.AmmoDropClipPercentMax);
        Field("damageConeAngle").Check(previous.DamageConeAngle, value.DamageConeAngle);
        Field("bulletExplosionDamageMultiplier").Check(previous.BulletExplosionDamageMultiplier, value.BulletExplosionDamageMultiplier);
        Field("bulletExplosionRadiusMultiplier").Check(previous.BulletExplosionRadiusMultiplier, value.BulletExplosionRadiusMultiplier);
        Field("projectileCurvature").Check(previous.ProjectileCurvature, value.ProjectileCurvature);
    }

    private void Check(WeaponPositionalMovementFields previous, WeaponPositionalMovementFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("positionMoveRate").Check(previous.PositionMoveRate, value.PositionMoveRate);
        Field("positionProneMoveRate").Check(previous.PositionProneMoveRate, value.PositionProneMoveRate);
        Field("standMoveMinSpeed").Check(previous.StandMoveMinSpeed, value.StandMoveMinSpeed);
        Field("duckedMoveMinSpeed").Check(previous.DuckedMoveMinSpeed, value.DuckedMoveMinSpeed);
        Field("proneMoveMinSpeed").Check(previous.ProneMoveMinSpeed, value.ProneMoveMinSpeed);
        Field("positionRotationRate").Check(previous.PositionRotationRate, value.PositionRotationRate);
        Field("positionProneRotationRate").Check(previous.PositionProneRotationRate, value.PositionProneRotationRate);
        Field("standRotationMinSpeed").Check(previous.StandRotationMinSpeed, value.StandRotationMinSpeed);
        Field("duckedRotationMinSpeed").Check(previous.DuckedRotationMinSpeed, value.DuckedRotationMinSpeed);
        Field("proneRotationMinSpeed").Check(previous.ProneRotationMinSpeed, value.ProneRotationMinSpeed);
    }

    private void Check(WeaponProjectileFields previous, WeaponProjectileFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("lowAmmoWarningThreshold").Check(previous.LowAmmoWarningThreshold, value.LowAmmoWarningThreshold);
        Field("ricochetChance").Check(previous.RicochetChance, value.RicochetChance);
        Field("parallelBounce").Check(previous.ParallelBounce, value.ParallelBounce);
        Field("perpendicularBounce").Check(previous.PerpendicularBounce, value.PerpendicularBounce);
        Field("projectileColor").Check(previous.ProjectileColor, value.ProjectileColor);
        Field("maxSteeringAcceleration").Check(previous.MaxSteeringAcceleration, value.MaxSteeringAcceleration);
        Field("adsAimPitch").Check(previous.AdsAimPitch, value.AdsAimPitch);
        Field("adsCrosshairInFraction").Check(previous.AdsCrosshairInFraction, value.AdsCrosshairInFraction);
        Field("adsCrosshairOutFraction").Check(previous.AdsCrosshairOutFraction, value.AdsCrosshairOutFraction);
        Field("gunKickAndDistance").Check(previous.GunKickAndDistance, value.GunKickAndDistance);
    }

    private void Check(WeaponOverlayFields previous, WeaponOverlayFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("width").Check(previous.Width, value.Width);
        Field("height").Check(previous.Height, value.Height);
        Field("widthSplitscreen").Check(previous.WidthSplitscreen, value.WidthSplitscreen);
        Field("heightSplitscreen").Check(previous.HeightSplitscreen, value.HeightSplitscreen);
    }

    private void Check(WeaponTurnSpeedAndRangeFields previous, WeaponTurnSpeedAndRangeFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("minVerticalTurnSpeed").Check(previous.MinVerticalTurnSpeed, value.MinVerticalTurnSpeed);
        Field("minHorizontalTurnSpeed").Check(previous.MinHorizontalTurnSpeed, value.MinHorizontalTurnSpeed);
        Field("maxVerticalTurnSpeed").Check(previous.MaxVerticalTurnSpeed, value.MaxVerticalTurnSpeed);
        Field("maxHorizontalTurnSpeed").Check(previous.MaxHorizontalTurnSpeed, value.MaxHorizontalTurnSpeed);
        Field("pitchConvergenceTime").Check(previous.PitchConvergenceTime, value.PitchConvergenceTime);
        Field("yawConvergenceTime").Check(previous.YawConvergenceTime, value.YawConvergenceTime);
        Field("suppressionTime").Check(previous.SuppressionTime, value.SuppressionTime);
        Field("maxRange").Check(previous.MaxRange, value.MaxRange);
        Field("animationHorizontalRotateIncrement").Check(previous.AnimationHorizontalRotateIncrement, value.AnimationHorizontalRotateIncrement);
        Field("playerPositionDistance").Check(previous.PlayerPositionDistance, value.PlayerPositionDistance);
    }

    private void Check(WeaponTurretFields previous, WeaponTurretFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("barrelSpinSpeed").Check(previous.BarrelSpinSpeed, value.BarrelSpinSpeed);
        Field("barrelSpinUpTime").Check(previous.BarrelSpinUpTime, value.BarrelSpinUpTime);
        Field("barrelSpinDownTime").Check(previous.BarrelSpinDownTime, value.BarrelSpinDownTime);
    }

    private void Check(WeaponVariantDef previous, WeaponVariantDef value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("adsZoomFov").Check(previous.AdsZoomFov, value.AdsZoomFov);
        Field("penetrateMultiplier").Check(previous.PenetrateMultiplier, value.PenetrateMultiplier);
        Field("adsViewKickCenterSpeed").Check(previous.AdsViewKickCenterSpeed, value.AdsViewKickCenterSpeed);
        Field("hipViewKickCenterSpeed").Check(previous.HipViewKickCenterSpeed, value.HipViewKickCenterSpeed);
        Field("adsDofStart").Check(previous.AdsDofStart, value.AdsDofStart);
        Field("adsDofEnd").Check(previous.AdsDofEnd, value.AdsDofEnd);
        Field("aiVsAiAccuracyGraphKnots").Check(previous.AiVsAiAccuracyGraphKnots, value.AiVsAiAccuracyGraphKnots);
        Field("aiVsPlayerAccuracyGraphKnots").Check(previous.AiVsPlayerAccuracyGraphKnots, value.AiVsPlayerAccuracyGraphKnots);
    }

    private void Check(WeaponViewMovementFields previous, WeaponViewMovementFields value)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(value);
        Field("standMove").Check(previous.StandMove, value.StandMove);
        Field("standRotation").Check(previous.StandRotation, value.StandRotation);
        Field("strafeMove").Check(previous.StrafeMove, value.StrafeMove);
        Field("strafeRotation").Check(previous.StrafeRotation, value.StrafeRotation);
        Field("duckedOffset").Check(previous.DuckedOffset, value.DuckedOffset);
        Field("duckedMove").Check(previous.DuckedMove, value.DuckedMove);
        Field("duckedRotation").Check(previous.DuckedRotation, value.DuckedRotation);
        Field("proneOffset").Check(previous.ProneOffset, value.ProneOffset);
        Field("proneMove").Check(previous.ProneMove, value.ProneMove);
        Field("proneRotation").Check(previous.ProneRotation, value.ProneRotation);
    }

    private void Check(float previous, float value)
    {
        if (float.IsFinite(value)) return;

        if (_report is { } report)
        {
            report.Issues.Add(new AssetValidationIssue(report.Path,
                "Imported non-finite float is preserved; replace it with a finite value before editing this field.",
                AssetValidationSeverity.Warning));
        }
        else if (BitConverter.SingleToInt32Bits(previous) != BitConverter.SingleToInt32Bits(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "New Weapon float values must be finite.");
        }
    }

    private void Check(Vec2 previous, Vec2 value)
    {
        Field("x").Check(previous.a, value.a);
        Field("y").Check(previous.b, value.b);
    }

    private void Check(Vec3 previous, Vec3 value)
    {
        Field("x").Check(previous.X, value.X);
        Field("y").Check(previous.Y, value.Y);
        Field("z").Check(previous.Z, value.Z);
    }

    private void Check(IReadOnlyList<float> previous, IReadOnlyList<float> value)
    {
        for (int index = 0; index < value.Count; index++)
            Index(index).Check(index < previous.Count ? previous[index] : default, value[index]);
    }

    private void Check(IReadOnlyList<Vec2> previous, IReadOnlyList<Vec2> value)
    {
        for (int index = 0; index < value.Count; index++)
            Index(index).Check(index < previous.Count ? previous[index] : default, value[index]);
    }
}
