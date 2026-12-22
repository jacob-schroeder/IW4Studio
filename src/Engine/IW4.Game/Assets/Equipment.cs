using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Material;
using IW4.Game.ScriptStrings;
using Vec2 = IW4.Game.Math.Vec2;

namespace IW4.Game.Assets.Weapon
{
    public sealed class WeaponVariantDef
    {
        public const int SerializedSize = 116, HideTagCount = 32;
        public int Offset { get; init; }
        public XString InternalNamePointer { get; init; }  public string? InternalName { get; init; }
        public XPointer<WeaponDef> DefinitionPointer { get; init; }  public WeaponDef? Definition { get; init; }
        public XString DisplayNamePointer { get; init; }  public string? DisplayName { get; init; }
        public XPointer<ushort[]> HideTagsPointer { get; init; }
        public IReadOnlyList<ScriptStringReference> HideTags { get; init; } = [];
        public XPointer<XString[]> AnimationNamesPointer { get; init; }
        public IReadOnlyList<XString> AnimationNamePointers { get; init; } = [];
        public IReadOnlyList<string?> AnimationNames { get; init; } = [];
        public float AdsZoomFov { get; init; }
        public int AdsTransitionInTime { get; init; }  public int AdsTransitionOutTime { get; init; }
        public int ClipSize { get; init; }
        public WeaponImpactType ImpactType { get; init; }
        public int FireTime { get; init; }
        public WeaponIconRatio DpadIconRatio { get; init; }
        public float PenetrateMultiplier { get; init; }  public float AdsViewKickCenterSpeed { get; init; }
        public float HipViewKickCenterSpeed { get; init; }
        public XString AlternateWeaponNamePointer { get; init; }  public string? AlternateWeaponName { get; init; }
        public uint AlternateWeaponIndex { get; init; }
        public int AlternateRaiseTime { get; init; }
        public XPointer<MaterialAsset> KillIconPointer { get; init; }  public XPointer<MaterialAsset> DpadIconPointer { get; init; }
        public MaterialAsset? KillIcon { get; init; }  public MaterialAsset? DpadIcon { get; init; }
        public int FireAnimLength { get; init; }  public int FirstRaiseTime { get; init; }
        public int AmmoDropStockMax { get; init; }
        public float AdsDofStart { get; init; }  public float AdsDofEnd { get; init; }
        public ushort AiVsAiAccuracyGraphKnotCount { get; init; }  public ushort AiVsPlayerAccuracyGraphKnotCount { get; init; }
        public XPointer<Vec2[]> AiVsAiAccuracyGraphKnotsPointer { get; init; }
        public IReadOnlyList<Vec2> AiVsAiAccuracyGraphKnots { get; init; } = [];
        public XPointer<Vec2[]> AiVsPlayerAccuracyGraphKnotsPointer { get; init; }
        public IReadOnlyList<Vec2> AiVsPlayerAccuracyGraphKnots { get; init; } = [];
        public byte MotionTracker { get; init; }  public byte Enhanced { get; init; }
        public byte DpadIconShowsAmmo { get; init; }  public byte Padding73 { get; init; }
    }

    public sealed class WeaponAsset : BaseAsset
    {
        // NativePoolCopySize is the DB_AddXAsset copy window. Only the 0x74-byte variant root is serialized here.
        public const int SerializedSize = WeaponVariantDef.SerializedSize, NativePoolCopySize = 1668;
        public override XAssetType SerializedAssetType => XAssetType.Weapon;
        public WeaponVariantDef Variant { get; init; } = new();

        public string? Name => Variant.InternalName;
        public override string? SerializedAssetName => Name;
        public string? DisplayName => Variant.DisplayName;
        public WeaponDef? Definition => Variant.Definition;
    }
}

namespace IW4.Game.Assets.Vehicle
{
    public sealed record VehicleVec3(float X, float Y, float Z)
    {
        public VehicleVec3() : this(0f, 0f, 0f) { }
    }

    public sealed record VehicleSoundAliasField(int Offset, XPointer<string> Pointer, XPointer<string> ValuePointer, string? Value)
    {
        public static VehicleSoundAliasField Empty { get; } = new(0, default, default, null);
    }

    public sealed class VehicleEngineSoundFields
    {
        public VehicleSoundAliasField IdleLowSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField IdleHighSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField EngineLowSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField EngineHighSound { get; init; } = VehicleSoundAliasField.Empty;
        public float EngineSoundSpeed { get; init; }
        public VehicleSoundAliasField EngineStartUpSound { get; init; } = VehicleSoundAliasField.Empty;
        public int EngineStartUpLength { get; init; }
        public VehicleSoundAliasField EngineShutdownSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField EngineIdleSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField EngineSustainSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField EngineRampUpSound { get; init; } = VehicleSoundAliasField.Empty;
        public int EngineRampUpLength { get; init; }
        public VehicleSoundAliasField EngineRampDownSound { get; init; } = VehicleSoundAliasField.Empty;
        public int EngineRampDownLength { get; init; }
    }

    public sealed class VehicleSuspensionSoundFields
    {
        public VehicleSoundAliasField SuspensionSoftSound { get; init; } = VehicleSoundAliasField.Empty;
        public float SuspensionSoftCompression { get; init; }
        public VehicleSoundAliasField SuspensionHardSound { get; init; } = VehicleSoundAliasField.Empty;
        public float SuspensionHardCompression { get; init; }
    }

    public sealed class VehicleFakeBodyTuning
    {
        public float AccelPitch { get; init; }  public float AccelRoll { get; init; }
        public float VelPitch { get; init; }  public float VelRoll { get; init; }
        public float SideVelPitch { get; init; }  public float PitchStrength { get; init; }
        public float RollStrength { get; init; }  public float PitchDampening { get; init; }
        public float RollDampening { get; init; }  public float BoatRockingAmplitude { get; init; }
        public float BoatRockingPeriod { get; init; }  public float BoatRockingRotationPeriod { get; init; }
        public float BoatRockingFadeoutSpeed { get; init; }  public float BoatBouncingMinForce { get; init; }
        public float BoatBouncingMaxForce { get; init; }  public float BoatBouncingRate { get; init; }
        public float BoatBouncingFadeinSpeed { get; init; }  public float BoatBouncingFadeoutSteeringAngle { get; init; }
    }

    public sealed class VehiclePhysDef
    {
        public const int SerializedSize = 180;
        public const int OffsetInVehicleDef = 168;
        public int PhysicsEnabled { get; init; }
        public bool IsPhysicsEnabled => PhysicsEnabled is not 0;
        public XPointer<string> PhysPresetNamePointer { get; init; }  public string? PhysPresetName { get; init; }
        public XPointer<PhysPresetAsset> PhysPresetPointer { get; init; }  public PhysPresetAsset? PhysPreset { get; init; }
        public XPointer<string> AccelGraphNamePointer { get; init; }  public string? AccelGraphName { get; init; }
        public VehicleAxleType SteeringAxle { get; init; }  public VehicleAxleType PowerAxle { get; init; }
        public VehicleAxleType BrakingAxle { get; init; }
        public float TopSpeed { get; init; }  public float ReverseSpeed { get; init; }
        public float MaxVelocity { get; init; }  public float MaxPitch { get; init; }
        public float MaxRoll { get; init; }  public float SuspensionTravelFront { get; init; }
        public float SuspensionTravelRear { get; init; }  public float SuspensionStrengthFront { get; init; }
        public float SuspensionDampingFront { get; init; }  public float SuspensionStrengthRear { get; init; }
        public float SuspensionDampingRear { get; init; }  public float FrictionBraking { get; init; }
        public float FrictionCoasting { get; init; }  public float FrictionTopSpeed { get; init; }
        public float FrictionSide { get; init; }  public float FrictionSideRear { get; init; }
        public float VelocityDependentSlip { get; init; }  public float RollStability { get; init; }
        public float RollResistance { get; init; }  public float PitchResistance { get; init; }
        public float YawResistance { get; init; }  public float UprightStrengthPitch { get; init; }
        public float UprightStrengthRoll { get; init; }  public float TargetAirPitch { get; init; }
        public float AirYawTorque { get; init; }  public float AirPitchTorque { get; init; }
        public float MinimumMomentumForCollision { get; init; }  public float CollisionLaunchForceScale { get; init; }
        public float WreckedMassScale { get; init; }  public float WreckedBodyFriction { get; init; }
        public float MinimumJoltForNotify { get; init; }  public float SlipThresholdFront { get; init; }
        public float SlipThresholdRear { get; init; }  public float SlipFricScaleFront { get; init; }
        public float SlipFricScaleRear { get; init; }  public float SlipFricRateFront { get; init; }
        public float SlipFricRateRear { get; init; }  public float SlipYawTorque { get; init; }
    }

    public sealed class VehicleDefAsset : BaseAsset
    {
        public const int SerializedSize = 720;
        public const int ScriptStringOffset = 464, ScriptStringCount = 4;
        public const int SurfaceSoundOffset = 580, SurfaceSoundCount = 31;
        public override XAssetType SerializedAssetType => XAssetType.Vehicle;
        public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public VehicleType Type { get; init; }
        public XPointer<string> UseHintStringPointer { get; init; }  public string? UseHintString { get; init; }
        public int Health { get; init; }  public int QuadBarrel { get; init; }
        public float TexScrollScale { get; init; }  public float TopSpeed { get; init; }
        public float Accel { get; init; }  public float RotRate { get; init; }
        public float RotAccel { get; init; }  public float MaxBodyPitch { get; init; }
        public float MaxBodyRoll { get; init; }
        public VehicleFakeBodyTuning FakeBody { get; init; } = new();
        public float CollisionDamage { get; init; }  public float CollisionSpeed { get; init; }
        public VehicleVec3 KillcamOffset { get; init; } = new();
        public int PlayerProtected { get; init; }  public int BulletDamage { get; init; }
        public int ArmorPiercingDamage { get; init; }  public int GrenadeDamage { get; init; }
        public int ProjectileDamage { get; init; }  public int ProjectileSplashDamage { get; init; }
        public int HeavyExplosiveDamage { get; init; }
        public VehiclePhysDef Phys { get; init; } = new();
        public float BoostDuration { get; init; }  public float BoostRechargeTime { get; init; }
        public float BoostAcceleration { get; init; }  public float SuspensionTravel { get; init; }
        public float MaxSteeringAngle { get; init; }  public float SteeringLerp { get; init; }
        public float MinSteeringScale { get; init; }  public float MinSteeringSpeed { get; init; }
        public int CamLookEnabled { get; init; }
        public float CamLerp { get; init; }  public float CamPitchInfluence { get; init; }
        public float CamRollInfluence { get; init; }  public float CamFovIncrease { get; init; }
        public float CamFovOffset { get; init; }  public float CamFovSpeed { get; init; }
        public XPointer<string> TurretWeaponNamePointer { get; init; }  public string? TurretWeaponName { get; init; }
        public XPointer<WeaponAsset> TurretWeaponPointer { get; init; }  public WeaponAsset? TurretWeapon { get; init; }
        public WeaponVariantDef? TurretWeaponVariant => TurretWeapon?.Variant;
        public float TurretHorizSpanLeft { get; init; }  public float TurretHorizSpanRight { get; init; }
        public float TurretVertSpanUp { get; init; }  public float TurretVertSpanDown { get; init; }
        public float TurretRotRate { get; init; }
        public VehicleSoundAliasField TurretSpinSound { get; init; } = VehicleSoundAliasField.Empty;
        public VehicleSoundAliasField TurretStopSound { get; init; } = VehicleSoundAliasField.Empty;
        public int TrophyEnabled { get; init; }
        public float TrophyRadius { get; init; }  public float TrophyInactiveRadius { get; init; }
        public int TrophyAmmoCount { get; init; }
        public float TrophyReloadTime { get; init; }
        public XBlockAddress? ScriptStringsAddress { get; init; }
        public IReadOnlyList<ScriptStringReference> TrophyTags { get; init; } = [];
        public XPointer<MaterialAsset> CompassFriendlyIconPointer { get; init; }
        public MaterialAsset? CompassFriendlyIcon { get; init; }
        public XPointer<MaterialAsset> CompassEnemyIconPointer { get; init; }  public MaterialAsset? CompassEnemyIcon { get; init; }
        public int CompassIconWidth { get; init; }  public int CompassIconHeight { get; init; }
        public VehicleEngineSoundFields EngineSounds { get; init; } = new();
        public VehicleSuspensionSoundFields SuspensionSounds { get; init; } = new();
        public VehicleSoundAliasField CollisionSound { get; init; } = VehicleSoundAliasField.Empty;
        public float CollisionBlendSpeed { get; init; }
        public VehicleSoundAliasField SpeedSound { get; init; } = VehicleSoundAliasField.Empty;
        public float SpeedSoundBlendSpeed { get; init; }
        public XPointer<string> SurfaceSoundPrefixPointer { get; init; }  public string? SurfaceSoundPrefix { get; init; }
        public IReadOnlyList<VehicleSoundAliasField> SurfaceSoundFields { get; init; } = [];
        public float SurfaceSoundBlendSpeed { get; init; }  public float SlideVolume { get; init; }
        public float SlideBlendSpeed { get; init; }  public float InAirPitch { get; init; }
    }
}
