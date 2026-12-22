using IW4.Game.Assets;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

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

        var d = definition;
        var bytes = Pack(d, true);
        var p = d.Phys;
        if (bytes.AsSpan().ContainsAnyExcept((byte)0) ||
            d.UseHintString != null || p.PhysPresetName != null || p.PhysPreset != null ||
            p.AccelGraphName != null || d.TurretWeaponName != null || d.TurretWeapon != null ||
            d.CompassFriendlyIcon != null || d.CompassEnemyIcon != null || d.SurfaceSoundPrefix != null ||
            d.UseHintStringPointer.Raw != 0 || p.PhysPresetNamePointer.Raw != 0 || p.PhysPresetPointer.Raw != 0 ||
            p.AccelGraphNamePointer.Raw != 0 || d.TurretWeaponNamePointer.Raw != 0 || d.TurretWeaponPointer.Raw != 0 ||
            d.CompassFriendlyIconPointer.Raw != 0 || d.CompassEnemyIconPointer.Raw != 0 || d.SurfaceSoundPrefixPointer.Raw != 0 ||
            d.TrophyTags.Any(t => !t.HasResolvedValue || t.Text != d.TrophyTags[0].Text) ||
            Sounds(d).Any(s => s.Field is not { Pointer.Raw: 0, ValuePointer.Raw: 0, Value: null }))
            throw new InvalidDataException("A comma-prefixed Vehicle provider must have a zeroed reference body and identical resolved trophy tags.");
        return ExternalAssetLinkPlan.Create(key, XAssetType.Vehicle, originalSerializedName, freeze, d.TrophyTags);
    }

    VehicleLinkPlan(AssetKey key, string name, VehicleDefAsset d, LinkAssetFreezeScope freeze)
        : base(key, name, freeze.FreezeProviderName(name, 0, "Asset.Name"))
    {
        Root = LinkStorageSymbol.CreateSourceBytes(XFileBlockType.TEMP, Pack(d, false), 4);
        var links = new List<(int Offset, LinkOperation Op)> { (0, NameOperation(Root, 0)) };
        var p = d.Phys;
        Text(8, "UseHintString", d.UseHintString, d.UseHintStringPointer.Untyped);
        Text(0xac, "Phys.PhysPresetName", p.PhysPresetName, p.PhysPresetNamePointer.Untyped);
        Asset(0xb0, "Phys.PhysPreset", p.PhysPreset, p.PhysPresetPointer.Untyped, XAssetType.PhysPreset);
        Text(0xb4, "Phys.AccelGraphName", p.AccelGraphName, p.AccelGraphNamePointer.Untyped);
        Text(0x198, "TurretWeaponName", d.TurretWeaponName, d.TurretWeaponNamePointer.Untyped);
        Asset(0x19c, "TurretWeapon", d.TurretWeapon, d.TurretWeaponPointer.Untyped, XAssetType.Weapon);
        Asset(0x1d8, "CompassFriendlyIcon", d.CompassFriendlyIcon, d.CompassFriendlyIconPointer.Untyped, XAssetType.Material);
        Asset(0x1dc, "CompassEnemyIcon", d.CompassEnemyIcon, d.CompassEnemyIconPointer.Untyped, XAssetType.Material);
        Text(0x240, "SurfaceSoundPrefix", d.SurfaceSoundPrefix, d.SurfaceSoundPrefixPointer.Untyped);

        foreach (var (at, member, field) in Sounds(d))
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

        for (int i = 0; i < d.TrophyTags.Count; ++i)
        {
            var tag = TrophyTagOperation(Root, i, d.TrophyTags[i]);
            links.Add((tag.Cell.Offset, tag));
        }
        // Capture visits all sound wrappers together, the loader walks the root in address order.
        links.Sort((a, b) => a.Offset.CompareTo(b.Offset));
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

    static IEnumerable<(int Offset, string Member, VehicleSoundAliasField Field)> Sounds(VehicleDefAsset d)
    {
        var e = d.EngineSounds;
        var s = d.SuspensionSounds;
        yield return (0x1b4, "TurretSpinSound", d.TurretSpinSound);
        yield return (0x1b8, "TurretStopSound", d.TurretStopSound);
        yield return (0x1e8, "EngineSounds.IdleLowSound", e.IdleLowSound);
        yield return (0x1ec, "EngineSounds.IdleHighSound", e.IdleHighSound);
        yield return (0x1f0, "EngineSounds.EngineLowSound", e.EngineLowSound);
        yield return (0x1f4, "EngineSounds.EngineHighSound", e.EngineHighSound);
        yield return (0x1fc, "EngineSounds.EngineStartUpSound", e.EngineStartUpSound);
        yield return (0x204, "EngineSounds.EngineShutdownSound", e.EngineShutdownSound);
        yield return (0x208, "EngineSounds.EngineIdleSound", e.EngineIdleSound);
        yield return (0x20c, "EngineSounds.EngineSustainSound", e.EngineSustainSound);
        yield return (0x210, "EngineSounds.EngineRampUpSound", e.EngineRampUpSound);
        yield return (0x218, "EngineSounds.EngineRampDownSound", e.EngineRampDownSound);
        yield return (0x220, "SuspensionSounds.SuspensionSoftSound", s.SuspensionSoftSound);
        yield return (0x228, "SuspensionSounds.SuspensionHardSound", s.SuspensionHardSound);
        yield return (0x230, "CollisionSound", d.CollisionSound);
        yield return (0x238, "SpeedSound", d.SpeedSound);
        for (int i = 0; i < d.SurfaceSoundFields.Count; i++)
            yield return (checked(VehicleDefAsset.SurfaceSoundOffset + 4 * i), $"SurfaceSoundFields[{i}]", d.SurfaceSoundFields[i]);
    }

    static byte[] Pack(VehicleDefAsset d, bool external)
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

        if (d.Type == VehicleType.Count || !Enum.IsDefined(d.Type))
            throw new InvalidDataException("Vehicle.Type is not a defined serialized type.");
        var p = d.Phys ?? throw Missing("Phys");
        Axle(p.SteeringAxle, "SteeringAxle");
        Axle(p.PowerAxle, "PowerAxle");
        Axle(p.BrakingAxle, "BrakingAxle");
        var b = d.FakeBody ?? throw Missing("FakeBody");
        var k = d.KillcamOffset ?? throw Missing("KillcamOffset");
        var e = d.EngineSounds ?? throw Missing("EngineSounds");
        var s = d.SuspensionSounds ?? throw Missing("SuspensionSounds");
        Count("TrophyTags", d.TrophyTags.Count, VehicleDefAsset.ScriptStringCount);
        for (int i = 0; i < d.TrophyTags.Count; i++)
            if (d.TrophyTags[i] == null) throw Missing($"TrophyTags[{i}]");
        Count("SurfaceSoundFields", d.SurfaceSoundFields.Count, VehicleDefAsset.SurfaceSoundCount);

        var body = new LinkTemplateWriter(VehicleDefAsset.SerializedSize);
        void Integers(params ReadOnlySpan<int> words) { foreach (var w in words) body.WriteInt32(w); }
        void Floats(params ReadOnlySpan<float> values) { foreach (var v in values) body.WriteSingle(v); }

        Integers(0, (int)d.Type, 0, d.Health, d.QuadBarrel);
        Floats(d.TexScrollScale, d.TopSpeed, d.Accel, d.RotRate, d.RotAccel, d.MaxBodyPitch, d.MaxBodyRoll,
            b.AccelPitch, b.AccelRoll, b.VelPitch, b.VelRoll, b.SideVelPitch, b.PitchStrength, b.RollStrength,
            b.PitchDampening, b.RollDampening, b.BoatRockingAmplitude, b.BoatRockingPeriod, b.BoatRockingRotationPeriod,
            b.BoatRockingFadeoutSpeed, b.BoatBouncingMinForce, b.BoatBouncingMaxForce, b.BoatBouncingRate,
            b.BoatBouncingFadeinSpeed, b.BoatBouncingFadeoutSteeringAngle, d.CollisionDamage, d.CollisionSpeed, k.X, k.Y, k.Z);
        Integers(d.PlayerProtected, d.BulletDamage, d.ArmorPiercingDamage, d.GrenadeDamage, d.ProjectileDamage,
            d.ProjectileSplashDamage, d.HeavyExplosiveDamage, p.PhysicsEnabled, 0, 0, 0,
            (int)p.SteeringAxle, (int)p.PowerAxle, (int)p.BrakingAxle);
        Floats(p.TopSpeed, p.ReverseSpeed, p.MaxVelocity, p.MaxPitch, p.MaxRoll, p.SuspensionTravelFront,
            p.SuspensionTravelRear, p.SuspensionStrengthFront, p.SuspensionDampingFront, p.SuspensionStrengthRear,
            p.SuspensionDampingRear, p.FrictionBraking, p.FrictionCoasting, p.FrictionTopSpeed, p.FrictionSide,
            p.FrictionSideRear, p.VelocityDependentSlip, p.RollStability, p.RollResistance, p.PitchResistance,
            p.YawResistance, p.UprightStrengthPitch, p.UprightStrengthRoll, p.TargetAirPitch, p.AirYawTorque,
            p.AirPitchTorque, p.MinimumMomentumForCollision, p.CollisionLaunchForceScale, p.WreckedMassScale,
            p.WreckedBodyFriction, p.MinimumJoltForNotify, p.SlipThresholdFront, p.SlipThresholdRear, p.SlipFricScaleFront,
            p.SlipFricScaleRear, p.SlipFricRateFront, p.SlipFricRateRear, p.SlipYawTorque, d.BoostDuration,
            d.BoostRechargeTime, d.BoostAcceleration, d.SuspensionTravel, d.MaxSteeringAngle, d.SteeringLerp,
            d.MinSteeringScale, d.MinSteeringSpeed);
        Integers(d.CamLookEnabled);
        Floats(d.CamLerp, d.CamPitchInfluence, d.CamRollInfluence, d.CamFovIncrease, d.CamFovOffset, d.CamFovSpeed);
        body.Skip(8);
        Floats(d.TurretHorizSpanLeft, d.TurretHorizSpanRight, d.TurretVertSpanUp, d.TurretVertSpanDown, d.TurretRotRate);
        Integers(0, 0, d.TrophyEnabled);
        Floats(d.TrophyRadius, d.TrophyInactiveRadius);
        Integers(d.TrophyAmmoCount);
        Floats(d.TrophyReloadTime);
        body.Skip(2 * VehicleDefAsset.ScriptStringCount);
        Integers(0, 0, d.CompassIconWidth, d.CompassIconHeight);
        body.Skip(16);
        Floats(e.EngineSoundSpeed);
        Integers(0, e.EngineStartUpLength, 0, 0, 0, 0, e.EngineRampUpLength, 0, e.EngineRampDownLength);
        Floats(0, s.SuspensionSoftCompression, 0, s.SuspensionHardCompression,
            0, d.CollisionBlendSpeed, 0, d.SpeedSoundBlendSpeed);
        body.Skip(4 + 4 * VehicleDefAsset.SurfaceSoundCount);
        Floats(d.SurfaceSoundBlendSpeed, d.SlideVolume, d.SlideBlendSpeed, d.InAirPitch);
        return body.Complete();
    }
}
