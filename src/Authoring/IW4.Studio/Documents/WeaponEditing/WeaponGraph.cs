using IW4.Game.Assets;
using IW4.Game.Assets.Weapon;
using IW4.Game.Math;

namespace IW4.Studio.Documents;

internal static class WeaponGraph
{
    internal static WeaponAsset Copy(WeaponAsset source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponAsset
        {
            Variant = Copy(source.Variant)
        };
    }

    internal static WeaponVariantDef Copy(WeaponVariantDef source, string? variantName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponVariantDef
        {
            Offset = source.Offset,
            InternalNamePointer = variantName is null ? source.InternalNamePointer : default,
            InternalName = variantName ?? source.InternalName,
            DefinitionPointer = source.DefinitionPointer,
            Definition = source.Definition is null ? null : Copy(source.Definition),
            DisplayNamePointer = source.DisplayNamePointer,
            DisplayName = source.DisplayName,
            HideTagsPointer = source.HideTagsPointer,
            HideTags = CopyList(source.HideTags),
            AnimationNamesPointer = source.AnimationNamesPointer,
            AnimationNamePointers = CopyList(source.AnimationNamePointers),
            AnimationNames = CopyList(source.AnimationNames),
            AdsZoomFov = source.AdsZoomFov,
            AdsTransitionInTime = source.AdsTransitionInTime,
            AdsTransitionOutTime = source.AdsTransitionOutTime,
            ClipSize = source.ClipSize,
            ImpactType = source.ImpactType,
            FireTime = source.FireTime,
            DpadIconRatio = source.DpadIconRatio,
            PenetrateMultiplier = source.PenetrateMultiplier,
            AdsViewKickCenterSpeed = source.AdsViewKickCenterSpeed,
            HipViewKickCenterSpeed = source.HipViewKickCenterSpeed,
            AlternateWeaponNamePointer = source.AlternateWeaponNamePointer,
            AlternateWeaponName = source.AlternateWeaponName,
            AlternateWeaponIndex = source.AlternateWeaponIndex,
            AlternateRaiseTime = source.AlternateRaiseTime,
            KillIconPointer = source.KillIconPointer,
            DpadIconPointer = source.DpadIconPointer,
            KillIcon = source.KillIcon,
            DpadIcon = source.DpadIcon,
            FireAnimLength = source.FireAnimLength,
            FirstRaiseTime = source.FirstRaiseTime,
            AmmoDropStockMax = source.AmmoDropStockMax,
            AdsDofStart = source.AdsDofStart,
            AdsDofEnd = source.AdsDofEnd,
            AiVsAiAccuracyGraphKnotCount = source.AiVsAiAccuracyGraphKnotCount,
            AiVsPlayerAccuracyGraphKnotCount = source.AiVsPlayerAccuracyGraphKnotCount,
            AiVsAiAccuracyGraphKnotsPointer = source.AiVsAiAccuracyGraphKnotsPointer,
            AiVsAiAccuracyGraphKnots = CopyList(source.AiVsAiAccuracyGraphKnots),
            AiVsPlayerAccuracyGraphKnotsPointer = source.AiVsPlayerAccuracyGraphKnotsPointer,
            AiVsPlayerAccuracyGraphKnots = CopyList(source.AiVsPlayerAccuracyGraphKnots),
            MotionTracker = source.MotionTracker,
            Enhanced = source.Enhanced,
            DpadIconShowsAmmo = source.DpadIconShowsAmmo,
            Padding73 = source.Padding73
        };
    }

    internal static WeaponDef Copy(WeaponDef source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Copy(source, source.InternalName);
    }

    internal static WeaponDef Copy(WeaponDef source, string? overlayDescription)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponDef
        {
            Offset = source.Offset,
            InternalNamePointer = source.InternalNamePointer,
            InternalName = overlayDescription,
            GunModelsPointer = source.GunModelsPointer,
            GunModelPointers = CopyList(source.GunModelPointers),
            GunModels = CopyList(source.GunModels),
            HandModelPointer = source.HandModelPointer,
            HandModel = source.HandModel,
            RightHandAnimationNamesPointer = source.RightHandAnimationNamesPointer,
            RightHandAnimationNamePointers = CopyList(source.RightHandAnimationNamePointers),
            RightHandAnimationNames = CopyList(source.RightHandAnimationNames),
            LeftHandAnimationNamesPointer = source.LeftHandAnimationNamesPointer,
            LeftHandAnimationNamePointers = CopyList(source.LeftHandAnimationNamePointers),
            LeftHandAnimationNames = CopyList(source.LeftHandAnimationNames),
            ModeNamePointer = source.ModeNamePointer,
            ModeName = source.ModeName,
            NoteTrackMaps = Copy(source.NoteTrackMaps),
            PlayerAnimType = source.PlayerAnimType,
            WeaponType = source.WeaponType,
            WeaponClass = source.WeaponClass,
            PenetrateType = source.PenetrateType,
            InventoryType = source.InventoryType,
            FireType = source.FireType,
            OffhandClass = source.OffhandClass,
            Stance = source.Stance,
            FlashEffects = CopyFields(source.FlashEffects),
            PrimarySounds = Copy(source.PrimarySounds),
            BounceSoundPointer = source.BounceSoundPointer,
            BounceSounds = CopyList(source.BounceSounds, Copy),
            ShellEjectEffects = CopyFields(source.ShellEjectEffects),
            Reticle = CopyFields(source.Reticle),
            ViewMovement = CopyFields(source.ViewMovement),
            PositionalMovement = CopyFields(source.PositionalMovement),
            WorldGunModelsPointer = source.WorldGunModelsPointer,
            WorldGunModelPointers = CopyList(source.WorldGunModelPointers),
            WorldGunModels = CopyList(source.WorldGunModels),
            WorldClipModelPointer = source.WorldClipModelPointer,
            WorldClipModel = source.WorldClipModel,
            RocketModelPointer = source.RocketModelPointer,
            RocketModel = source.RocketModel,
            KnifeModelPointer = source.KnifeModelPointer,
            KnifeModel = source.KnifeModel,
            WorldKnifeModelPointer = source.WorldKnifeModelPointer,
            WorldKnifeModel = source.WorldKnifeModel,
            Icons = CopyFields(source.Icons),
            Ammo = CopyFields(source.Ammo),
            Overlay = CopyFields(source.Overlay),
            Timing = CopyFields(source.Timing),
            AimMovementTuning = CopyFields(source.AimMovementTuning),
            AdsViewAndSpread = CopyFields(source.AdsViewAndSpread),
            PhysCollmapPointer = source.PhysCollmapPointer,
            PhysCollmap = source.PhysCollmap,
            PhysCollmapName = source.PhysCollmapName,
            Physics = CopyFields(source.Physics),
            Projectile = Copy(source.Projectile),
            Accuracy = Copy(source.Accuracy),
            TurnSpeedAndRange = CopyFields(source.TurnSpeedAndRange),
            Hints = CopyFields(source.Hints),
            ScriptNamePointer = source.ScriptNamePointer,
            ScriptName = source.ScriptName,
            AdsTransitionInRate = source.AdsTransitionInRate,
            AdsTransitionOutRate = source.AdsTransitionOutRate,
            MinDamage = source.MinDamage,
            MinPlayerDamage = source.MinPlayerDamage,
            MaxDamageRange = source.MaxDamageRange,
            MinDamageRange = source.MinDamageRange,
            DestabilizationRateTime = source.DestabilizationRateTime,
            DestabilizationCurvatureMax = source.DestabilizationCurvatureMax,
            DestabilizeDistance = source.DestabilizeDistance,
            LocationDamageMultipliersPointer = source.LocationDamageMultipliersPointer,
            LocationDamageMultipliers = CopyList(source.LocationDamageMultipliers),
            Rumble = CopyFields(source.Rumble),
            TracerPointer = source.TracerPointer,
            Tracer = source.Tracer,
            TurretScopeZoomRate = source.TurretScopeZoomRate,
            TurretScopeZoomMin = source.TurretScopeZoomMin,
            TurretScopeZoomMax = source.TurretScopeZoomMax,
            TurretOverheatUpRate = source.TurretOverheatUpRate,
            TurretOverheatDownRate = source.TurretOverheatDownRate,
            TurretOverheatPenalty = source.TurretOverheatPenalty,
            Turret = Copy(source.Turret),
            MissileConeSound = CopyFields(source.MissileConeSound),
            TailFlags = CopyFields(source.TailFlags)
        };
    }

    private static WeaponAccuracyFields Copy(WeaponAccuracyFields source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponAccuracyFields
        {
            AiVsAiGraphNamePointer = source.AiVsAiGraphNamePointer,
            AiVsAiGraphName = source.AiVsAiGraphName,
            AiVsPlayerGraphNamePointer = source.AiVsPlayerGraphNamePointer,
            AiVsPlayerGraphName = source.AiVsPlayerGraphName,
            OriginalAiVsAiGraphKnotsPointer = source.OriginalAiVsAiGraphKnotsPointer,
            OriginalAiVsAiGraphKnots = CopyList(source.OriginalAiVsAiGraphKnots),
            OriginalAiVsPlayerGraphKnotsPointer = source.OriginalAiVsPlayerGraphKnotsPointer,
            OriginalAiVsPlayerGraphKnots = CopyList(source.OriginalAiVsPlayerGraphKnots),
            OriginalAiVsAiGraphKnotCount = source.OriginalAiVsAiGraphKnotCount,
            OriginalAiVsPlayerGraphKnotCount = source.OriginalAiVsPlayerGraphKnotCount,
            PositionReloadTransitionTime = source.PositionReloadTransitionTime,
            LeftArc = source.LeftArc,
            RightArc = source.RightArc,
            TopArc = source.TopArc,
            BottomArc = source.BottomArc,
            Accuracy = source.Accuracy,
            AiSpread = source.AiSpread,
            PlayerSpread = source.PlayerSpread
        };
    }

    private static WeaponSoundAliasField Copy(WeaponSoundAliasField source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponSoundAliasField
        {
            Pointer = source.Pointer,
            ValuePointer = source.ValuePointer,
            Name = source.Name
        };
    }

    private static WeaponNoteTrackMapEntry Copy(WeaponNoteTrackMapEntry source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponNoteTrackMapEntry
        {
            Key = source.Key,
            Value = source.Value
        };
    }

    private static WeaponPrimarySoundFields Copy(WeaponPrimarySoundFields source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = new WeaponPrimarySoundFields();
        var properties = WeaponProperties<WeaponPrimarySoundFields>.All;
        for (int index = 0; index < (int)WeaponPrimarySoundSlot.Count; index++)
        {
            var slot = (WeaponPrimarySoundSlot)index;
            properties[slot.ToString()].SetValue(copy, Copy(source.Get(slot)));
        }
        return copy;
    }

    private static WeaponNoteTrackMaps Copy(WeaponNoteTrackMaps source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponNoteTrackMaps
        {
            SoundMapKeysPointer = source.SoundMapKeysPointer,
            SoundMapValuesPointer = source.SoundMapValuesPointer,
            SoundMappings = CopyList(source.SoundMappings, Copy),
            RumbleMapKeysPointer = source.RumbleMapKeysPointer,
            RumbleMapValuesPointer = source.RumbleMapValuesPointer,
            RumbleMappings = CopyList(source.RumbleMappings, Copy)
        };
    }

    private static WeaponProjectileFields Copy(WeaponProjectileFields source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponProjectileFields
        {
            ModelPointer = source.ModelPointer,
            Model = source.Model,
            Explosion = source.Explosion,
            ExplosionEffectPointer = source.ExplosionEffectPointer,
            ExplosionEffect = source.ExplosionEffect,
            DudEffectPointer = source.DudEffectPointer,
            DudEffect = source.DudEffect,
            ExplosionSoundPointer = source.ExplosionSoundPointer,
            ExplosionSoundValuePointer = source.ExplosionSoundValuePointer,
            ExplosionSound = source.ExplosionSound,
            DudSoundPointer = source.DudSoundPointer,
            DudSoundValuePointer = source.DudSoundValuePointer,
            DudSound = source.DudSound,
            Stickiness = source.Stickiness,
            LowAmmoWarningThreshold = source.LowAmmoWarningThreshold,
            RicochetChance = source.RicochetChance,
            ParallelBouncePointer = source.ParallelBouncePointer,
            ParallelBounce = CopyList(source.ParallelBounce),
            PerpendicularBouncePointer = source.PerpendicularBouncePointer,
            PerpendicularBounce = CopyList(source.PerpendicularBounce),
            TrailEffectPointer = source.TrailEffectPointer,
            TrailEffect = source.TrailEffect,
            BeaconEffectPointer = source.BeaconEffectPointer,
            BeaconEffect = source.BeaconEffect,
            ProjectileColor = source.ProjectileColor,
            GuidedMissileType = source.GuidedMissileType,
            MaxSteeringAcceleration = source.MaxSteeringAcceleration,
            IgnitionDelay = source.IgnitionDelay,
            IgnitionEffectPointer = source.IgnitionEffectPointer,
            IgnitionEffect = source.IgnitionEffect,
            IgnitionSoundPointer = source.IgnitionSoundPointer,
            IgnitionSoundValuePointer = source.IgnitionSoundValuePointer,
            IgnitionSound = source.IgnitionSound,
            AdsAimPitch = source.AdsAimPitch,
            AdsCrosshairInFraction = source.AdsCrosshairInFraction,
            AdsCrosshairOutFraction = source.AdsCrosshairOutFraction,
            GunKickAndDistance = CopyFields(source.GunKickAndDistance)
        };
    }

    private static WeaponTurretFields Copy(WeaponTurretFields source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WeaponTurretFields
        {
            OverheatSoundPointer = source.OverheatSoundPointer,
            OverheatSoundValuePointer = source.OverheatSoundValuePointer,
            OverheatSound = source.OverheatSound,
            OverheatEffectPointer = source.OverheatEffectPointer,
            OverheatEffect = source.OverheatEffect,
            BarrelSpinRumblePointer = source.BarrelSpinRumblePointer,
            BarrelSpinRumble = source.BarrelSpinRumble,
            BarrelSpinSpeed = source.BarrelSpinSpeed,
            BarrelSpinUpTime = source.BarrelSpinUpTime,
            BarrelSpinDownTime = source.BarrelSpinDownTime,
            BarrelSpinMaxSoundPointer = source.BarrelSpinMaxSoundPointer,
            BarrelSpinMaxSoundValuePointer = source.BarrelSpinMaxSoundValuePointer,
            BarrelSpinMaxSound = source.BarrelSpinMaxSound,
            BarrelSpinUpSounds = CopyList(source.BarrelSpinUpSounds, Copy),
            BarrelSpinDownSounds = CopyList(source.BarrelSpinDownSounds, Copy)
        };
    }

    internal static bool Equal(WeaponVariantDef? left, WeaponVariantDef? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        StringEquals(left.InternalName, right.InternalName) &&
        Equal(left.Definition, right.Definition) &&
        StringEquals(left.DisplayName, right.DisplayName) &&
        ListsEqual(left.HideTags, right.HideTags, ScriptStringEquals) &&
        ListsEqual(left.AnimationNames, right.AnimationNames, StringEquals) &&
        FloatEquals(left.AdsZoomFov, right.AdsZoomFov) &&
        EqualityComparer<int>.Default.Equals(left.AdsTransitionInTime, right.AdsTransitionInTime) &&
        EqualityComparer<int>.Default.Equals(left.AdsTransitionOutTime, right.AdsTransitionOutTime) &&
        EqualityComparer<int>.Default.Equals(left.ClipSize, right.ClipSize) &&
        left.ImpactType == right.ImpactType &&
        EqualityComparer<int>.Default.Equals(left.FireTime, right.FireTime) &&
        left.DpadIconRatio == right.DpadIconRatio &&
        FloatEquals(left.PenetrateMultiplier, right.PenetrateMultiplier) &&
        FloatEquals(left.AdsViewKickCenterSpeed, right.AdsViewKickCenterSpeed) &&
        FloatEquals(left.HipViewKickCenterSpeed, right.HipViewKickCenterSpeed) &&
        StringEquals(left.AlternateWeaponName, right.AlternateWeaponName) &&
        EqualityComparer<uint>.Default.Equals(left.AlternateWeaponIndex, right.AlternateWeaponIndex) &&
        EqualityComparer<int>.Default.Equals(left.AlternateRaiseTime, right.AlternateRaiseTime) &&
        ProviderEquals(left.KillIcon, right.KillIcon) &&
        ProviderEquals(left.DpadIcon, right.DpadIcon) &&
        EqualityComparer<int>.Default.Equals(left.FireAnimLength, right.FireAnimLength) &&
        EqualityComparer<int>.Default.Equals(left.FirstRaiseTime, right.FirstRaiseTime) &&
        EqualityComparer<int>.Default.Equals(left.AmmoDropStockMax, right.AmmoDropStockMax) &&
        FloatEquals(left.AdsDofStart, right.AdsDofStart) &&
        FloatEquals(left.AdsDofEnd, right.AdsDofEnd) &&
        EqualityComparer<ushort>.Default.Equals(left.AiVsAiAccuracyGraphKnotCount, right.AiVsAiAccuracyGraphKnotCount) &&
        EqualityComparer<ushort>.Default.Equals(left.AiVsPlayerAccuracyGraphKnotCount, right.AiVsPlayerAccuracyGraphKnotCount) &&
        ListsEqual(left.AiVsAiAccuracyGraphKnots, right.AiVsAiAccuracyGraphKnots, Vec2Equals) &&
        ListsEqual(left.AiVsPlayerAccuracyGraphKnots, right.AiVsPlayerAccuracyGraphKnots, Vec2Equals) &&
        EqualityComparer<byte>.Default.Equals(left.MotionTracker, right.MotionTracker) &&
        EqualityComparer<byte>.Default.Equals(left.Enhanced, right.Enhanced) &&
        EqualityComparer<byte>.Default.Equals(left.DpadIconShowsAmmo, right.DpadIconShowsAmmo) &&
        EqualityComparer<byte>.Default.Equals(left.Padding73, right.Padding73);

    private static bool Equal(WeaponDef? left, WeaponDef? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        StringEquals(left.InternalName, right.InternalName) &&
        ListsEqual(left.GunModels, right.GunModels, ProviderEquals) &&
        ProviderEquals(left.HandModel, right.HandModel) &&
        ListsEqual(left.RightHandAnimationNames, right.RightHandAnimationNames, StringEquals) &&
        ListsEqual(left.LeftHandAnimationNames, right.LeftHandAnimationNames, StringEquals) &&
        StringEquals(left.ModeName, right.ModeName) &&
        Equal(left.NoteTrackMaps, right.NoteTrackMaps) &&
        EqualityComparer<int>.Default.Equals(left.PlayerAnimType, right.PlayerAnimType) &&
        EqualityComparer<WeaponType>.Default.Equals(left.WeaponType, right.WeaponType) &&
        EqualityComparer<WeaponClass>.Default.Equals(left.WeaponClass, right.WeaponClass) &&
        EqualityComparer<PenetrateType>.Default.Equals(left.PenetrateType, right.PenetrateType) &&
        EqualityComparer<WeaponInventoryType>.Default.Equals(left.InventoryType, right.InventoryType) &&
        EqualityComparer<WeaponFireType>.Default.Equals(left.FireType, right.FireType) &&
        EqualityComparer<OffhandClass>.Default.Equals(left.OffhandClass, right.OffhandClass) &&
        EqualityComparer<WeaponStance>.Default.Equals(left.Stance, right.Stance) &&
        EqualFields(left.FlashEffects, right.FlashEffects) &&
        Equal(left.PrimarySounds, right.PrimarySounds) &&
        ListsEqual(left.BounceSounds, right.BounceSounds, Equal) &&
        EqualFields(left.ShellEjectEffects, right.ShellEjectEffects) &&
        EqualFields(left.Reticle, right.Reticle) &&
        EqualFields(left.ViewMovement, right.ViewMovement) &&
        EqualFields(left.PositionalMovement, right.PositionalMovement) &&
        ListsEqual(left.WorldGunModels, right.WorldGunModels, ProviderEquals) &&
        ProviderEquals(left.WorldClipModel, right.WorldClipModel) &&
        ProviderEquals(left.RocketModel, right.RocketModel) &&
        ProviderEquals(left.KnifeModel, right.KnifeModel) &&
        ProviderEquals(left.WorldKnifeModel, right.WorldKnifeModel) &&
        EqualFields(left.Icons, right.Icons) &&
        EqualFields(left.Ammo, right.Ammo) &&
        EqualFields(left.Overlay, right.Overlay) &&
        EqualFields(left.Timing, right.Timing) &&
        EqualFields(left.AimMovementTuning, right.AimMovementTuning) &&
        EqualFields(left.AdsViewAndSpread, right.AdsViewAndSpread) &&
        ProviderEquals(left.PhysCollmap, right.PhysCollmap) &&
        StringEquals(left.PhysCollmapName, right.PhysCollmapName) &&
        EqualFields(left.Physics, right.Physics) &&
        Equal(left.Projectile, right.Projectile) &&
        Equal(left.Accuracy, right.Accuracy) &&
        EqualFields(left.TurnSpeedAndRange, right.TurnSpeedAndRange) &&
        EqualFields(left.Hints, right.Hints) &&
        StringEquals(left.ScriptName, right.ScriptName) &&
        FloatEquals(left.AdsTransitionInRate, right.AdsTransitionInRate) &&
        FloatEquals(left.AdsTransitionOutRate, right.AdsTransitionOutRate) &&
        EqualityComparer<int>.Default.Equals(left.MinDamage, right.MinDamage) &&
        EqualityComparer<int>.Default.Equals(left.MinPlayerDamage, right.MinPlayerDamage) &&
        FloatEquals(left.MaxDamageRange, right.MaxDamageRange) &&
        FloatEquals(left.MinDamageRange, right.MinDamageRange) &&
        FloatEquals(left.DestabilizationRateTime, right.DestabilizationRateTime) &&
        FloatEquals(left.DestabilizationCurvatureMax, right.DestabilizationCurvatureMax) &&
        EqualityComparer<int>.Default.Equals(left.DestabilizeDistance, right.DestabilizeDistance) &&
        ListsEqual(left.LocationDamageMultipliers, right.LocationDamageMultipliers, FloatEquals) &&
        EqualFields(left.Rumble, right.Rumble) &&
        ProviderEquals(left.Tracer, right.Tracer) &&
        FloatEquals(left.TurretScopeZoomRate, right.TurretScopeZoomRate) &&
        FloatEquals(left.TurretScopeZoomMin, right.TurretScopeZoomMin) &&
        FloatEquals(left.TurretScopeZoomMax, right.TurretScopeZoomMax) &&
        FloatEquals(left.TurretOverheatUpRate, right.TurretOverheatUpRate) &&
        FloatEquals(left.TurretOverheatDownRate, right.TurretOverheatDownRate) &&
        FloatEquals(left.TurretOverheatPenalty, right.TurretOverheatPenalty) &&
        Equal(left.Turret, right.Turret) &&
        EqualFields(left.MissileConeSound, right.MissileConeSound) &&
        EqualFields(left.TailFlags, right.TailFlags);

    private static bool Equal(WeaponAccuracyFields? left, WeaponAccuracyFields? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        StringEquals(left.AiVsAiGraphName, right.AiVsAiGraphName) &&
        StringEquals(left.AiVsPlayerGraphName, right.AiVsPlayerGraphName) &&
        ListsEqual(left.OriginalAiVsAiGraphKnots, right.OriginalAiVsAiGraphKnots, Vec2Equals) &&
        ListsEqual(left.OriginalAiVsPlayerGraphKnots, right.OriginalAiVsPlayerGraphKnots, Vec2Equals) &&
        EqualityComparer<ushort>.Default.Equals(left.OriginalAiVsAiGraphKnotCount, right.OriginalAiVsAiGraphKnotCount) &&
        EqualityComparer<ushort>.Default.Equals(left.OriginalAiVsPlayerGraphKnotCount, right.OriginalAiVsPlayerGraphKnotCount) &&
        EqualityComparer<int>.Default.Equals(left.PositionReloadTransitionTime, right.PositionReloadTransitionTime) &&
        FloatEquals(left.LeftArc, right.LeftArc) &&
        FloatEquals(left.RightArc, right.RightArc) &&
        FloatEquals(left.TopArc, right.TopArc) &&
        FloatEquals(left.BottomArc, right.BottomArc) &&
        FloatEquals(left.Accuracy, right.Accuracy) &&
        FloatEquals(left.AiSpread, right.AiSpread) &&
        FloatEquals(left.PlayerSpread, right.PlayerSpread);

    private static bool Equal(WeaponSoundAliasField? left, WeaponSoundAliasField? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        StringEquals(left.Name, right.Name);

    private static bool Equal(WeaponNoteTrackMapEntry? left, WeaponNoteTrackMapEntry? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        ScriptStringEquals(left.Key, right.Key) &&
        ScriptStringEquals(left.Value, right.Value);

    private static bool Equal(WeaponPrimarySoundFields? left, WeaponPrimarySoundFields? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;

        for (int index = 0; index < (int)WeaponPrimarySoundSlot.Count; index++)
        {
            var slot = (WeaponPrimarySoundSlot)index;
            if (!Equal(left.Get(slot), right.Get(slot))) return false;
        }
        return true;
    }

    private static bool Equal(WeaponNoteTrackMaps? left, WeaponNoteTrackMaps? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        ListsEqual(left.SoundMappings, right.SoundMappings, Equal) &&
        ListsEqual(left.RumbleMappings, right.RumbleMappings, Equal);

    private static bool Equal(WeaponProjectileFields? left, WeaponProjectileFields? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        ProviderEquals(left.Model, right.Model) &&
        EqualityComparer<WeaponProjectileExplosion>.Default.Equals(left.Explosion, right.Explosion) &&
        ProviderEquals(left.ExplosionEffect, right.ExplosionEffect) &&
        ProviderEquals(left.DudEffect, right.DudEffect) &&
        StringEquals(left.ExplosionSound, right.ExplosionSound) &&
        StringEquals(left.DudSound, right.DudSound) &&
        EqualityComparer<WeaponStickiness>.Default.Equals(left.Stickiness, right.Stickiness) &&
        FloatEquals(left.LowAmmoWarningThreshold, right.LowAmmoWarningThreshold) &&
        FloatEquals(left.RicochetChance, right.RicochetChance) &&
        ListsEqual(left.ParallelBounce, right.ParallelBounce, FloatEquals) &&
        ListsEqual(left.PerpendicularBounce, right.PerpendicularBounce, FloatEquals) &&
        ProviderEquals(left.TrailEffect, right.TrailEffect) &&
        ProviderEquals(left.BeaconEffect, right.BeaconEffect) &&
        Vec3Equals(left.ProjectileColor, right.ProjectileColor) &&
        EqualityComparer<GuidedMissileType>.Default.Equals(left.GuidedMissileType, right.GuidedMissileType) &&
        FloatEquals(left.MaxSteeringAcceleration, right.MaxSteeringAcceleration) &&
        EqualityComparer<int>.Default.Equals(left.IgnitionDelay, right.IgnitionDelay) &&
        ProviderEquals(left.IgnitionEffect, right.IgnitionEffect) &&
        StringEquals(left.IgnitionSound, right.IgnitionSound) &&
        FloatEquals(left.AdsAimPitch, right.AdsAimPitch) &&
        FloatEquals(left.AdsCrosshairInFraction, right.AdsCrosshairInFraction) &&
        FloatEquals(left.AdsCrosshairOutFraction, right.AdsCrosshairOutFraction) &&
        EqualFields(left.GunKickAndDistance, right.GunKickAndDistance);

    private static bool Equal(WeaponTurretFields? left, WeaponTurretFields? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        StringEquals(left.OverheatSound, right.OverheatSound) &&
        ProviderEquals(left.OverheatEffect, right.OverheatEffect) &&
        StringEquals(left.BarrelSpinRumble, right.BarrelSpinRumble) &&
        FloatEquals(left.BarrelSpinSpeed, right.BarrelSpinSpeed) &&
        FloatEquals(left.BarrelSpinUpTime, right.BarrelSpinUpTime) &&
        FloatEquals(left.BarrelSpinDownTime, right.BarrelSpinDownTime) &&
        StringEquals(left.BarrelSpinMaxSound, right.BarrelSpinMaxSound) &&
        ListsEqual(left.BarrelSpinUpSounds, right.BarrelSpinUpSounds, Equal) &&
        ListsEqual(left.BarrelSpinDownSounds, right.BarrelSpinDownSounds, Equal);

    // Shallow copies are sufficient for flat field groups. The owners above copy nested objects and lists.
    internal static T CopyFields<T>(T source) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = new T();
        foreach (var property in WeaponProperties<T>.All.Values)
            property.SetValue(copy, property.GetValue(source));
        return copy;
    }

    private static bool EqualFields<T>(T? left, T? right) where T : class
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;

        foreach (var property in WeaponProperties<T>.NonPointers)
        {
            if (!EqualValue(property.GetValue(left), property.GetValue(right))) return false;
        }
        return true;
    }

    internal static bool EqualValue(object? left, object? right) => (left, right) switch
    {
        (float a, float b) => FloatEquals(a, b),
        (Vec3 a, Vec3 b) => Vec3Equals(a, b),
        (BaseAsset a, BaseAsset b) => ProviderEquals(a, b),
        _ => Equals(left, right)
    };

    private static IReadOnlyList<T> CopyList<T>(IReadOnlyList<T> source) =>
        Array.AsReadOnly(source.ToArray());

    private static IReadOnlyList<TResult> CopyList<TSource, TResult>(
        IReadOnlyList<TSource> source,
        Func<TSource, TResult> copy) =>
        Array.AsReadOnly(source.Select(copy).ToArray());

    private static bool ListsEqual<T>(
        IReadOnlyList<T> left,
        IReadOnlyList<T> right,
        Func<T, T, bool>? equals = null)
    {
        if (left.Count != right.Count)
            return false;
        equals ??= EqualityComparer<T>.Default.Equals;
        for (int index = 0; index < left.Count; index++)
        {
            if (!equals(left[index], right[index]))
                return false;
        }
        return true;
    }

    private static bool FloatEquals(float left, float right) =>
        BitConverter.SingleToInt32Bits(left) == BitConverter.SingleToInt32Bits(right);

    private static bool Vec2Equals(Vec2 left, Vec2 right) =>
        FloatEquals(left.a, right.a) && FloatEquals(left.b, right.b);

    private static bool Vec3Equals(Vec3 left, Vec3 right) =>
        FloatEquals(left.X, right.X) && FloatEquals(left.Y, right.Y) &&
        FloatEquals(left.Z, right.Z);

    private static bool ScriptStringEquals(
        IW4.Game.ScriptStrings.ScriptStringReference left,
        IW4.Game.ScriptStrings.ScriptStringReference right) =>
        StringEquals(left.Text, right.Text);

    internal static bool ProviderEquals(BaseAsset? left, BaseAsset? right) =>
        ReferenceEquals(left, right) ||
        left is not null && right is not null &&
        left.SerializedAssetType == right.SerializedAssetType &&
        StringEquals(NormalizeName(left.SerializedAssetName),
            NormalizeName(right.SerializedAssetName));

    private static string? NormalizeName(string? value) =>
        value?.Replace('\\', '/').ToLowerInvariant();

    private static bool StringEquals(string? left, string? right) =>
        string.Equals(left, right, StringComparison.Ordinal);
}
