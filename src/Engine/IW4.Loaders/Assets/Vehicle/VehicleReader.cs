using IW4.Game.Assets.Material;
using IW4.Game.Assets.Physics;
using IW4.Game.Assets.Vehicle;
using IW4.Game.IO;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Loaders.Assets.Material;
using IW4.Loaders.Assets.Physics;
using IW4.Loaders.Assets.Weapon;
using IW4.Loaders.Database;
using IW4.Runtime.Database;
using WeaponAsset = IW4.Game.Assets.Weapon.WeaponAsset;
using NameCell = IW4.Game.Pointers.XPointer<string>;

namespace IW4.Loaders.Assets.Vehicle;

// Sound alias cells can share a previously materialized LARGE cell and its decoded string.
public sealed class VehicleDefLoader() : XAssetLoader<VehicleDefAsset>(
    XAssetType.Vehicle, VehicleDefAsset.SerializedSize, "VehicleDef")
{
    readonly PhysPresetLoader presets = new();
    readonly WeaponLoader weapons = new();
    readonly MaterialLoader icons = new();

    protected override VehicleDefAsset ReadBody(FastFileCursor cursor, XBlockAddress expectedRootAddress,
        DbLoadExecutionContext context)
    {
        int start = cursor.Offset;
        // Capture the original cells before resolving any nested assets.
        var cells = OpenRoot(cursor, expectedRootAddress, context, out var bytes, "Vehicle");
        var reader = context.PointerReader;
        XPointer<T> At<T>(int offset, XPointerResolutionMode mode = XPointerResolutionMode.AliasCell)
        {
            if (cells.Offset != offset) cells.Skip(offset - cells.Offset);
            return reader.ReadDeferredPointer<T>(cells, mode);
        }
        NameCell StringAt(int offset) => At<string>(offset, XPointerResolutionMode.Direct);

        var name = StringAt(0);
        var hint = StringAt(8);
        int physics = VehiclePhysDef.OffsetInVehicleDef;
        var presetName = StringAt(physics + 4);
        var preset = At<PhysPresetAsset>(physics + 8);
        var graph = StringAt(physics + 12);
        var weaponName = StringAt(0x198);
        var weapon = At<WeaponAsset>(0x19c);
        var spin = StringAt(0x1b4);
        var stop = StringAt(0x1b8);
        var friend = At<MaterialAsset>(0x1d8);
        var enemy = At<MaterialAsset>(0x1dc);
        int[] soundOffsets = [0x1e8, 0x1ec, 0x1f0, 0x1f4, 0x1fc, 0x204, 0x208, 0x20c,
            0x210, 0x218, 0x220, 0x228, 0x230, 0x238];
        var sounds = Array.ConvertAll(soundOffsets, StringAt);
        var prefix = StringAt(0x240);
        int surface = VehicleDefAsset.SurfaceSoundOffset;
        var surfaces = new NameCell[VehicleDefAsset.SurfaceSoundCount];
        for (int i = 0; i < surfaces.Length; ++i) surfaces[i] = StringAt(surface + 4 * i);

        var data = new FastFileCursor(bytes, expectedRootAddress);
        int I() => data.ReadInt32();
        float F() => data.ReadSingle();
        XPointer<T> Cell<T>(XPointer<T> field)
        {
            data.Skip(4);
            return field;
        }
        string? Text(NameCell field) => reader.LoadXString(cursor, field);
        VehicleSoundAliasField Sound(int offset, NameCell field)
        {
            if (data.Offset != offset)
                throw new InvalidDataException($"Vehicle sound alias parser at 0x{data.Offset:X}, expected 0x{offset:X}.");
            var value = Resolve(Cell(field).Untyped, cursor, context);
            return new(offset, field, value.ValuePointer, value.Value);
        }
        int nextSound = 0;
        VehicleSoundAliasField Next() => Sound(soundOffsets[nextSound], sounds[nextSound++]);
        VehicleSoundAliasField[] SurfaceSounds()
        {
            if (data.Offset != surface)
                throw new InvalidDataException($"Vehicle surface sound parser at 0x{data.Offset:X}, expected 0x{surface:X}.");
            var values = new VehicleSoundAliasField[surfaces.Length];
            for (int i = 0; i < values.Length; ++i) values[i] = Sound(checked(surface + 4 * i), surfaces[i]);
            return values;
        }

        var tagsAt = expectedRootAddress.Add(VehicleDefAsset.ScriptStringOffset);
        ScriptStringReference[] Tags()
        {
            var list = new ScriptStringReference[VehicleDefAsset.ScriptStringCount];
            for (int i = 0; i < list.Length; ++i)
            {
                var cell = tagsAt.Add(2 * i);
                list[i] = context.ZoneScriptStrings.Resolve(data.ReadUInt16(), cell, $"VehicleDef.TrophyTags[{i}]");
                context.Blocks.WriteUInt16(cell, list[i].RuntimeHandle.Value);
            }
            return list;
        }

        VehiclePhysDef Physics()
        {
            if (data.Offset != physics)
                throw new InvalidDataException($"VehiclePhysDef root parser started at 0x{data.Offset:X}, expected 0x{physics:X}.");
            return new VehiclePhysDef
            {
                PhysicsEnabled = I(), PhysPresetNamePointer = Cell(presetName), PhysPresetName = Text(presetName),
                PhysPresetPointer = Cell(preset), PhysPreset = presets.LoadFromPointer(cursor, preset.Untyped, context),
                AccelGraphNamePointer = Cell(graph), AccelGraphName = Text(graph),
                SteeringAxle = (VehicleAxleType)I(), PowerAxle = (VehicleAxleType)I(), BrakingAxle = (VehicleAxleType)I(),
                TopSpeed = F(), ReverseSpeed = F(), MaxVelocity = F(), MaxPitch = F(), MaxRoll = F(),
                SuspensionTravelFront = F(), SuspensionTravelRear = F(),
                SuspensionStrengthFront = F(), SuspensionDampingFront = F(),
                SuspensionStrengthRear = F(), SuspensionDampingRear = F(),
                FrictionBraking = F(), FrictionCoasting = F(), FrictionTopSpeed = F(),
                FrictionSide = F(), FrictionSideRear = F(), VelocityDependentSlip = F(),
                RollStability = F(), RollResistance = F(), PitchResistance = F(), YawResistance = F(),
                UprightStrengthPitch = F(), UprightStrengthRoll = F(), TargetAirPitch = F(),
                AirYawTorque = F(), AirPitchTorque = F(), MinimumMomentumForCollision = F(),
                CollisionLaunchForceScale = F(), WreckedMassScale = F(), WreckedBodyFriction = F(),
                MinimumJoltForNotify = F(), SlipThresholdFront = F(), SlipThresholdRear = F(),
                SlipFricScaleFront = F(), SlipFricScaleRear = F(),
                SlipFricRateFront = F(), SlipFricRateRear = F(), SlipYawTorque = F()
            };
        }

        using var block = new AssetBlock(context);
        var result = new VehicleDefAsset
        {
            Offset = start, RuntimeAddress = expectedRootAddress,
            NamePointer = Cell(name), Name = Text(name), Type = (VehicleType)I(),
            UseHintStringPointer = Cell(hint), UseHintString = Text(hint),
            Health = I(), QuadBarrel = I(), TexScrollScale = F(), TopSpeed = F(), Accel = F(),
            RotRate = F(), RotAccel = F(), MaxBodyPitch = F(), MaxBodyRoll = F(),
            FakeBody = new VehicleFakeBodyTuning
            {
                AccelPitch = F(), AccelRoll = F(), VelPitch = F(), VelRoll = F(), SideVelPitch = F(),
                PitchStrength = F(), RollStrength = F(), PitchDampening = F(), RollDampening = F(),
                BoatRockingAmplitude = F(), BoatRockingPeriod = F(), BoatRockingRotationPeriod = F(),
                BoatRockingFadeoutSpeed = F(), BoatBouncingMinForce = F(), BoatBouncingMaxForce = F(),
                BoatBouncingRate = F(), BoatBouncingFadeinSpeed = F(), BoatBouncingFadeoutSteeringAngle = F()
            },
            CollisionDamage = F(), CollisionSpeed = F(), KillcamOffset = new VehicleVec3(F(), F(), F()),
            PlayerProtected = I(), BulletDamage = I(), ArmorPiercingDamage = I(), GrenadeDamage = I(),
            ProjectileDamage = I(), ProjectileSplashDamage = I(), HeavyExplosiveDamage = I(),
            Phys = Physics(), BoostDuration = F(), BoostRechargeTime = F(), BoostAcceleration = F(),
            SuspensionTravel = F(), MaxSteeringAngle = F(), SteeringLerp = F(),
            MinSteeringScale = F(), MinSteeringSpeed = F(), CamLookEnabled = I(), CamLerp = F(),
            CamPitchInfluence = F(), CamRollInfluence = F(), CamFovIncrease = F(), CamFovOffset = F(), CamFovSpeed = F(),
            TurretWeaponNamePointer = Cell(weaponName), TurretWeaponName = Text(weaponName),
            TurretWeaponPointer = Cell(weapon), TurretWeapon = weapons.LoadFromPointer(cursor, weapon.Untyped, context),
            TurretHorizSpanLeft = F(), TurretHorizSpanRight = F(), TurretVertSpanUp = F(),
            TurretVertSpanDown = F(), TurretRotRate = F(), TurretSpinSound = Sound(0x1b4, spin),
            TurretStopSound = Sound(0x1b8, stop), TrophyEnabled = I(), TrophyRadius = F(),
            TrophyInactiveRadius = F(), TrophyAmmoCount = I(), TrophyReloadTime = F(),
            ScriptStringsAddress = tagsAt, TrophyTags = Tags(),
            CompassFriendlyIconPointer = Cell(friend),
            CompassFriendlyIcon = icons.LoadFromPointer(cursor, friend.Untyped, context),
            CompassEnemyIconPointer = Cell(enemy),
            CompassEnemyIcon = icons.LoadFromPointer(cursor, enemy.Untyped, context),
            CompassIconWidth = I(), CompassIconHeight = I(),
            EngineSounds = new VehicleEngineSoundFields
            {
                IdleLowSound = Next(), IdleHighSound = Next(), EngineLowSound = Next(), EngineHighSound = Next(),
                EngineSoundSpeed = F(), EngineStartUpSound = Next(), EngineStartUpLength = I(),
                EngineShutdownSound = Next(), EngineIdleSound = Next(), EngineSustainSound = Next(),
                EngineRampUpSound = Next(), EngineRampUpLength = I(), EngineRampDownSound = Next(), EngineRampDownLength = I()
            },
            SuspensionSounds = new VehicleSuspensionSoundFields
            {
                SuspensionSoftSound = Next(), SuspensionSoftCompression = F(),
                SuspensionHardSound = Next(), SuspensionHardCompression = F()
            },
            CollisionSound = Next(), CollisionBlendSpeed = F(), SpeedSound = Next(), SpeedSoundBlendSpeed = F(),
            SurfaceSoundPrefixPointer = Cell(prefix), SurfaceSoundPrefix = Text(prefix),
            SurfaceSoundFields = SurfaceSounds(), SurfaceSoundBlendSpeed = F(), SlideVolume = F(),
            SlideBlendSpeed = F(), InAirPitch = F()
        };
        if (data.Offset != SerializedSize)
            throw new InvalidDataException($"VehicleDef root parser stopped at 0x{data.Offset:X}, expected 0x{SerializedSize:X}.");
        return result;
    }

    static SoundAliasCellPayload Resolve(XPointerReference cell, FastFileCursor cursor, DbLoadExecutionContext db)
    {
        const string label = "snd_alias_list_name cell";
        switch (cell.Type)
        {
            case PointerType.Null: return SoundAliasCellPayload.Empty;
            case PointerType.Inline:
                var reader = db.PointerReader;
                reader.PatchInlinePointerCell(cell, 4);
                var root = new FastFileCursor(db.Blocks.Load(cursor, 4, out var at), at);
                var value = reader.ReadDeferredPointer<string>(root, XPointerResolutionMode.Direct);
                return db.RegisterMaterialized(at, new SoundAliasCellPayload(value, reader.LoadXString(cursor, value)), label);
            case PointerType.Offset:
                if (cell.ResolutionMode != XPointerResolutionMode.Direct || cell.PackedAddress is not { } address)
                    throw new InvalidDataException($"{label} pointer 0x{cell.Raw:X8} is not a packed direct pointer.");
                db.Blocks.ValidateMaterializedRange(address, 4, label, cell.Raw);
                if (db.TryGetMaterialized<SoundAliasCellPayload>(address, out var owner) && owner != null)
                    return owner;
                throw new InvalidDataException($"Packed snd_alias_list_name target {address} has no earlier materialized semantic owner.");
            default:
                throw new NotSupportedException($"{label} 0x{cell.Raw:X8} uses unsupported source sentinel {cell.Type}.");
        }
    }
}
