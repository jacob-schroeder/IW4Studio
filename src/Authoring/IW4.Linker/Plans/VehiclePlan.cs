using IW4.Game.Assets;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Each sound alias has a direct wrapper cell. Its name is an XString.
internal sealed class VehicleLinkPlan : AssetLinkPlan
{
    internal override LinkStorageSymbol Root { get; }

    internal static ScriptStringLinkOperation TrophyTagOperation(LinkStorageSymbol root, int index,
        ScriptStringReference? value)
    {
        int offset = VehicleDefAsset.ScriptStringOffset + 2 * index;
        return new(new(root, offset), value ?? new ScriptStringReference(0, null, default, default), $"Vehicle.TrophyTags[{index}]");
    }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        VehicleDefAsset definition, LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(freeze);
        if (!originalSerializedName.StartsWith(','))
            return new VehicleLinkPlan(key, originalSerializedName, definition, freeze);

        var bytes = Pack(definition, true);
        var physics = definition.Phys;
        if (bytes.AsSpan().ContainsAnyExcept((byte)0) ||
            definition.UseHintString != null || physics.PhysPresetName != null || physics.PhysPreset != null ||
            physics.AccelGraphName != null || definition.TurretWeaponName != null || definition.TurretWeapon != null ||
            definition.CompassFriendlyIcon != null || definition.CompassEnemyIcon != null || definition.SurfaceSoundPrefix != null ||
            definition.UseHintStringPointer.Raw != 0 || physics.PhysPresetNamePointer.Raw != 0 || physics.PhysPresetPointer.Raw != 0 ||
            physics.AccelGraphNamePointer.Raw != 0 || definition.TurretWeaponNamePointer.Raw != 0 || definition.TurretWeaponPointer.Raw != 0 ||
            definition.CompassFriendlyIconPointer.Raw != 0 || definition.CompassEnemyIconPointer.Raw != 0 || definition.SurfaceSoundPrefixPointer.Raw != 0 ||
            definition.TrophyTags.Any(tag => !tag.HasResolvedValue || tag.Text != definition.TrophyTags[0].Text) ||
            Sounds(definition).Any(sound => sound.Field is not { Pointer.Raw: 0, ValuePointer.Raw: 0, Value: null }))
            throw new InvalidDataException("A comma-prefixed Vehicle provider must have a zeroed reference body and identical resolved trophy tags.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.Vehicle, originalSerializedName, freeze, definition.TrophyTags);
    }

    VehicleLinkPlan(AssetKey key, string name, VehicleDefAsset vehicle, LinkAssetFreezeScope freeze)
        : base(key, name, freeze.FreezeProviderName(name, 0, "Asset.Name"))
    {
        Root = LinkStorageSymbol.CreateSourceBytes(XFileBlockType.TEMP, Pack(vehicle, false), 4);
        var links = new List<(int Offset, LinkOperation Op)> { (0, NameOperation(Root, 0)) };
        var physics = vehicle.Phys;
        Text(8, "UseHintString", vehicle.UseHintString, vehicle.UseHintStringPointer.Untyped);
        Text(0xac, "Phys.PhysPresetName", physics.PhysPresetName, physics.PhysPresetNamePointer.Untyped);
        Asset(0xb0, "Phys.PhysPreset", physics.PhysPreset, physics.PhysPresetPointer.Untyped, XAssetType.PhysPreset);
        Text(0xb4, "Phys.AccelGraphName", physics.AccelGraphName, physics.AccelGraphNamePointer.Untyped);
        Text(0x198, "TurretWeaponName", vehicle.TurretWeaponName, vehicle.TurretWeaponNamePointer.Untyped);
        Asset(0x19c, "TurretWeapon", vehicle.TurretWeapon, vehicle.TurretWeaponPointer.Untyped, XAssetType.Weapon);
        Asset(0x1d8, "CompassFriendlyIcon", vehicle.CompassFriendlyIcon, vehicle.CompassFriendlyIconPointer.Untyped, XAssetType.Material);
        Asset(0x1dc, "CompassEnemyIcon", vehicle.CompassEnemyIcon, vehicle.CompassEnemyIconPointer.Untyped, XAssetType.Material);
        Text(0x240, "SurfaceSoundPrefix", vehicle.SurfaceSoundPrefix, vehicle.SurfaceSoundPrefixPointer.Untyped);

        foreach (var (at, member, field) in Sounds(vehicle))
        {
            ArgumentNullException.ThrowIfNull(field);
            string path = "Vehicle." + member;
            if (field.Offset != 0 && field.Offset != at)
                throw new InvalidDataException($"{path} retains root offset 0x{field.Offset:X}, expected 0x{at:X}.");
            var outer = field.Pointer.Untyped;
            var inner = field.ValuePointer.Untyped;
            string? sound = field.Value;
            if (sound == null)
            {
                if (inner.Type != PointerType.Null)
                    throw new NotSupportedException($"{path} retains a non-null nested XString pointer without semantic text.");
                if (outer.Type == PointerType.Null) continue;
            }
            string nested = path + ".Value";
            var text = sound == null ? null : freeze.FreezeRequiredXString(sound, inner, nested);
            var target = freeze.FreezeStorage(outer, new byte[4], XFileBlockType.LARGE, 4,
                (owner, offset) => IndirectXStringOperations(owner, offset, text, sound, XAssetType.Sound, nested), path);
            links.Add((at, DirectOperation(Root, at, target, path)));
        }

        for (int i = 0; i < vehicle.TrophyTags.Count; ++i)
        {
            var tag = TrophyTagOperation(Root, i, vehicle.TrophyTags[i]);
            links.Add((tag.Cell.Offset, tag));
        }
        // Capture visits all sound wrappers together, the loader walks the root in address order.
        links.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        Root.FreezeOperations(links.Select(pair => pair.Op));

        void Text(int at, string member, string? value, XPointerReference pointer)
        {
            string path = "Vehicle." + member;
            if (value != null)
                links.Add((at, XStringOperation(Root, at, freeze.FreezeRequiredXString(value, pointer, path), path)));
            else if (pointer.Type != PointerType.Null)
                throw new NotSupportedException($"{path} retains a non-null pointer without semantic text.");
        }

        void Asset(int at, string member, BaseAsset? asset, XPointerReference pointer, XAssetType type)
        {
            var dep = FreezeProviderDependency(pointer, asset, type, "Vehicle." + member,
                allowExternalReference: freeze.IsAuthoredDetached && asset?.SerializedAssetName?.StartsWith(',') == true);
            if (dep is {} value) links.Add((at, ProviderOperation(Root, at, value)));
        }
    }

    static IEnumerable<(int Offset, string Member, VehicleSoundAliasField Field)> Sounds(VehicleDefAsset vehicle)
    {
        var engine = vehicle.EngineSounds;
        var suspension = vehicle.SuspensionSounds;
        yield return (0x1b4, "TurretSpinSound", vehicle.TurretSpinSound);
        yield return (0x1b8, "TurretStopSound", vehicle.TurretStopSound);
        yield return (0x1e8, "EngineSounds.IdleLowSound", engine.IdleLowSound);
        yield return (0x1ec, "EngineSounds.IdleHighSound", engine.IdleHighSound);
        yield return (0x1f0, "EngineSounds.EngineLowSound", engine.EngineLowSound);
        yield return (0x1f4, "EngineSounds.EngineHighSound", engine.EngineHighSound);
        yield return (0x1fc, "EngineSounds.EngineStartUpSound", engine.EngineStartUpSound);
        yield return (0x204, "EngineSounds.EngineShutdownSound", engine.EngineShutdownSound);
        yield return (0x208, "EngineSounds.EngineIdleSound", engine.EngineIdleSound);
        yield return (0x20c, "EngineSounds.EngineSustainSound", engine.EngineSustainSound);
        yield return (0x210, "EngineSounds.EngineRampUpSound", engine.EngineRampUpSound);
        yield return (0x218, "EngineSounds.EngineRampDownSound", engine.EngineRampDownSound);
        yield return (0x220, "SuspensionSounds.SuspensionSoftSound", suspension.SuspensionSoftSound);
        yield return (0x228, "SuspensionSounds.SuspensionHardSound", suspension.SuspensionHardSound);
        yield return (0x230, "CollisionSound", vehicle.CollisionSound);
        yield return (0x238, "SpeedSound", vehicle.SpeedSound);
        for (int i = 0; i < vehicle.SurfaceSoundFields.Count; i++)
            yield return (checked(VehicleDefAsset.SurfaceSoundOffset + 4 * i), $"SurfaceSoundFields[{i}]", vehicle.SurfaceSoundFields[i]);
    }

    static byte[] Pack(VehicleDefAsset vehicle, bool external)
    {
        static InvalidDataException Missing(string member) => new($"Vehicle.{member} cannot be null.");
        static void Axle(VehicleAxleType axle, string member)
        {
            if (axle == VehicleAxleType.Count || !Enum.IsDefined(axle))
                throw new InvalidDataException($"Vehicle.Phys.{member} is not a defined serialized axle type.");
        }
        void Count(string member, int actual, int required)
        {
            if (actual != required && (!external || actual != 0))
                throw new InvalidDataException($"Vehicle.{member} requires exactly {required} entries.");
        }

        if (vehicle.Type == VehicleType.Count || !Enum.IsDefined(vehicle.Type))
            throw new InvalidDataException("Vehicle.Type is not a defined serialized type.");
        var physics = vehicle.Phys ?? throw Missing("Phys");
        Axle(physics.SteeringAxle, "SteeringAxle");
        Axle(physics.PowerAxle, "PowerAxle");
        Axle(physics.BrakingAxle, "BrakingAxle");
        var bodyTuning = vehicle.FakeBody ?? throw Missing("FakeBody");
        var killcam = vehicle.KillcamOffset ?? throw Missing("KillcamOffset");
        var engine = vehicle.EngineSounds ?? throw Missing("EngineSounds");
        var suspension = vehicle.SuspensionSounds ?? throw Missing("SuspensionSounds");
        Count("TrophyTags", vehicle.TrophyTags.Count, VehicleDefAsset.ScriptStringCount);
        for (int i = 0; i < vehicle.TrophyTags.Count; i++)
            if (vehicle.TrophyTags[i] == null) throw Missing($"TrophyTags[{i}]");
        Count("SurfaceSoundFields", vehicle.SurfaceSoundFields.Count, VehicleDefAsset.SurfaceSoundCount);

        var body = new LinkTemplateWriter(VehicleDefAsset.SerializedSize);
        void Integers(params ReadOnlySpan<int> words) { foreach (var word in words) body.WriteInt32(word); }
        void Floats(params ReadOnlySpan<float> values) { foreach (var value in values) body.WriteSingle(value); }

        Integers(0, (int)vehicle.Type, 0, vehicle.Health, vehicle.QuadBarrel);
        Floats(vehicle.TexScrollScale, vehicle.TopSpeed, vehicle.Accel, vehicle.RotRate, vehicle.RotAccel,
            vehicle.MaxBodyPitch, vehicle.MaxBodyRoll, bodyTuning.AccelPitch, bodyTuning.AccelRoll,
            bodyTuning.VelPitch, bodyTuning.VelRoll, bodyTuning.SideVelPitch, bodyTuning.PitchStrength,
            bodyTuning.RollStrength, bodyTuning.PitchDampening, bodyTuning.RollDampening,
            bodyTuning.BoatRockingAmplitude, bodyTuning.BoatRockingPeriod, bodyTuning.BoatRockingRotationPeriod,
            bodyTuning.BoatRockingFadeoutSpeed, bodyTuning.BoatBouncingMinForce, bodyTuning.BoatBouncingMaxForce,
            bodyTuning.BoatBouncingRate, bodyTuning.BoatBouncingFadeinSpeed,
            bodyTuning.BoatBouncingFadeoutSteeringAngle, vehicle.CollisionDamage, vehicle.CollisionSpeed,
            killcam.X, killcam.Y, killcam.Z);
        Integers(vehicle.PlayerProtected, vehicle.BulletDamage, vehicle.ArmorPiercingDamage, vehicle.GrenadeDamage,
            vehicle.ProjectileDamage, vehicle.ProjectileSplashDamage, vehicle.HeavyExplosiveDamage,
            physics.PhysicsEnabled, 0, 0, 0, (int)physics.SteeringAxle, (int)physics.PowerAxle,
            (int)physics.BrakingAxle);
        Floats(physics.TopSpeed, physics.ReverseSpeed, physics.MaxVelocity, physics.MaxPitch, physics.MaxRoll,
            physics.SuspensionTravelFront, physics.SuspensionTravelRear, physics.SuspensionStrengthFront,
            physics.SuspensionDampingFront, physics.SuspensionStrengthRear, physics.SuspensionDampingRear,
            physics.FrictionBraking, physics.FrictionCoasting, physics.FrictionTopSpeed, physics.FrictionSide,
            physics.FrictionSideRear, physics.VelocityDependentSlip, physics.RollStability, physics.RollResistance,
            physics.PitchResistance, physics.YawResistance, physics.UprightStrengthPitch,
            physics.UprightStrengthRoll, physics.TargetAirPitch, physics.AirYawTorque, physics.AirPitchTorque,
            physics.MinimumMomentumForCollision, physics.CollisionLaunchForceScale, physics.WreckedMassScale,
            physics.WreckedBodyFriction, physics.MinimumJoltForNotify, physics.SlipThresholdFront,
            physics.SlipThresholdRear, physics.SlipFricScaleFront, physics.SlipFricScaleRear,
            physics.SlipFricRateFront, physics.SlipFricRateRear, physics.SlipYawTorque, vehicle.BoostDuration,
            vehicle.BoostRechargeTime, vehicle.BoostAcceleration, vehicle.SuspensionTravel,
            vehicle.MaxSteeringAngle, vehicle.SteeringLerp, vehicle.MinSteeringScale, vehicle.MinSteeringSpeed);
        Integers(vehicle.CamLookEnabled);
        Floats(vehicle.CamLerp, vehicle.CamPitchInfluence, vehicle.CamRollInfluence, vehicle.CamFovIncrease,
            vehicle.CamFovOffset, vehicle.CamFovSpeed);
        body.Skip(8);
        Floats(vehicle.TurretHorizSpanLeft, vehicle.TurretHorizSpanRight, vehicle.TurretVertSpanUp,
            vehicle.TurretVertSpanDown, vehicle.TurretRotRate);
        Integers(0, 0, vehicle.TrophyEnabled);
        Floats(vehicle.TrophyRadius, vehicle.TrophyInactiveRadius);
        Integers(vehicle.TrophyAmmoCount);
        Floats(vehicle.TrophyReloadTime);
        body.Skip(2 * VehicleDefAsset.ScriptStringCount);
        Integers(0, 0, vehicle.CompassIconWidth, vehicle.CompassIconHeight);
        body.Skip(16);
        Floats(engine.EngineSoundSpeed);
        Integers(0, engine.EngineStartUpLength, 0, 0, 0, 0, engine.EngineRampUpLength, 0,
            engine.EngineRampDownLength);
        Floats(0, suspension.SuspensionSoftCompression, 0, suspension.SuspensionHardCompression, 0,
            vehicle.CollisionBlendSpeed, 0, vehicle.SpeedSoundBlendSpeed);
        body.Skip(4 + 4 * VehicleDefAsset.SurfaceSoundCount);
        Floats(vehicle.SurfaceSoundBlendSpeed, vehicle.SlideVolume, vehicle.SlideBlendSpeed, vehicle.InAirPitch);
        return body.Complete();
    }
}
