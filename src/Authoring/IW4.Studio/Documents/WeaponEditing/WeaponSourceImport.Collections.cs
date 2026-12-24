using IW4.Formats.SourceFormat.Weapon;
using IW4.Game.Assets;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XModel;
using IW4.Game.ScriptStrings;
using IW4.Game.Zone;

namespace IW4.Studio.Documents;

public static partial class WeaponSourceImport
{
    private static bool TryApplyCollectionField(
        WeaponDraft draft, string key, string value, Func<XAssetType, string, BaseAsset?> resolve)
    {
        if (key == "hideTags")
        {
            ApplyHideTags(draft, value);
            return true;
        }
        if (key is "notetrackSoundMap" or "notetrackRumbleMap")
        {
            ApplyNoteTrackMap(draft, key, value);
            return true;
        }
        if (key == "bounceSound")
        {
            ApplyBounceSound(draft, value);
            return true;
        }
        if (TryModelIndex(key, "gunModel", out int modelIndex))
        {
            RequireMaterialized(draft.Definition!.GunModels.Count,
                WeaponDef.GunModelCount, key);
            draft.SetDefinitionGunModels(modelIndex,
                ResolveAsset<XModelAsset>(value, key, resolve, XAssetType.XModel));
            return true;
        }
        if (TryModelIndex(key, "worldModel", out modelIndex))
        {
            RequireMaterialized(draft.Definition!.WorldGunModels.Count,
                WeaponDef.GunModelCount, key);
            draft.SetDefinitionWorldGunModels(modelIndex,
                ResolveAsset<XModelAsset>(value, key, resolve, XAssetType.XModel));
            return true;
        }
        if (TryAnimation(draft, key, value))
            return true;
        if (WeaponExchange.TryGetPrimarySoundSlot(key, out WeaponPrimarySoundSlot soundSlot))
        {
            draft.SetPrimarySoundName(soundSlot, NullableText(value));
            return true;
        }
        if (TryTurretSound(draft, key, value))
            return true;
        if (WeaponExchange.TryGetHitLocation(key, out HitLocation location))
        {
            RequireMaterialized(draft.Definition!.LocationDamageMultipliers.Count,
                (int)HitLocation.Count, key);
            draft.SetDefinitionLocationDamageMultipliers((int)location,
                ParseFloat(value, key));
            return true;
        }
        if (TryBounceValue(draft, key, value))
            return true;
        return false;
    }

    private static bool TryModelIndex(string key, string prefix, out int index)
    {
        index = -1;
        if (key == prefix)
        {
            index = 0;
            return true;
        }
        if (!key.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(key.AsSpan(prefix.Length), out int oneBased) ||
            oneBased < 2 || oneBased > WeaponDef.GunModelCount)
            return false;
        index = oneBased - 1;
        return true;
    }

    private static bool TryAnimation(WeaponDraft draft, string key, string value)
    {
        if (WeaponExchange.TryGetAnimationSlot(key, out WeaponAnimationSlot slot))
        {
            RequireMaterialized(draft.Variant.AnimationNames.Count,
                (int)WeaponAnimationSlot.Count, key);
            draft.SetVariantAnimationNames((int)slot, NullableText(value));
            return true;
        }
        if (key.Length <= 1 || key[^1] is not ('R' or 'L') ||
            !WeaponExchange.TryGetAnimationSlot(key[..^1], out slot))
            return false;
        if (key[^1] == 'R')
        {
            RequireMaterialized(draft.Definition!.RightHandAnimationNames.Count,
                (int)WeaponAnimationSlot.Count, key);
            draft.SetDefinitionRightHandAnimationNames((int)slot, NullableText(value));
        }
        else
        {
            RequireMaterialized(draft.Definition!.LeftHandAnimationNames.Count,
                (int)WeaponAnimationSlot.Count, key);
            draft.SetDefinitionLeftHandAnimationNames((int)slot, NullableText(value));
        }
        return true;
    }

    private static bool TryTurretSound(WeaponDraft draft, string key, string value)
    {
        const string up = "turretBarrelSpinUpSnd";
        const string down = "turretBarrelSpinDownSnd";
        bool isUp = key.StartsWith(up, StringComparison.Ordinal);
        string prefix = isUp ? up : down;
        if (!key.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(key.AsSpan(prefix.Length), out int oneBased) ||
            oneBased < 1 || oneBased > (int)WeaponTurretBarrelSpinSoundSlot.Count)
            return false;
        IReadOnlyList<WeaponSoundAliasField> sounds = isUp
            ? draft.Definition!.Turret.BarrelSpinUpSounds
            : draft.Definition!.Turret.BarrelSpinDownSounds;
        RequireMaterialized(sounds.Count,
            (int)WeaponTurretBarrelSpinSoundSlot.Count, key);
        int index = oneBased - 1;
        WeaponSoundAliasField field = WithSoundName(sounds[index], NullableText(value));
        if (isUp)
            draft.SetDefinitionTurretBarrelSpinUpSounds(index, field);
        else
            draft.SetDefinitionTurretBarrelSpinDownSounds(index, field);
        return true;
    }

    private static bool TryBounceValue(WeaponDraft draft, string key, string value)
    {
        bool parallel = key.StartsWith("parallel", StringComparison.Ordinal);
        string prefix = parallel ? "parallel" : "perpendicular";
        if (!key.StartsWith(prefix, StringComparison.Ordinal) ||
            !key.EndsWith("Bounce", StringComparison.Ordinal) ||
            !WeaponExchange.TryGetSurfaceIndex(
                key[prefix.Length..(key.Length - "Bounce".Length)], out int index))
            return false;
        IReadOnlyList<float> values = parallel
            ? draft.Definition!.Projectile.ParallelBounce
            : draft.Definition!.Projectile.PerpendicularBounce;
        RequireMaterialized(values.Count, (int)MaterialSurfaceType.Count, key);
        float parsed = ParseFloat(value, key);
        if (parallel)
            draft.SetDefinitionProjectileParallelBounce(index, parsed);
        else
            draft.SetDefinitionProjectilePerpendicularBounce(index, parsed);
        return true;
    }

    private static void ApplyBounceSound(WeaponDraft draft, string prefix)
    {
        IReadOnlyList<WeaponSoundAliasField> sounds = draft.Definition!.BounceSounds;
        RequireMaterialized(sounds.Count, (int)MaterialSurfaceType.Count,
            "bounceSound");
        for (int index = 0; index < sounds.Count; index++)
        {
            string? name = prefix.Length == 0 ? null :
                prefix + WeaponExchange.GetBounceSoundSuffix(index);
            draft.SetDefinitionBounceSounds(index, WithSoundName(sounds[index], name));
        }
    }

    private static void ApplyHideTags(WeaponDraft draft, string value)
    {
        IReadOnlyList<ScriptStringReference> tags = draft.Variant.HideTags;
        RequireMaterialized(tags.Count, WeaponVariantDef.HideTagCount, "hideTags");
        string[] lines = SplitLines(value, WeaponVariantDef.HideTagCount, "hideTags");
        for (int index = 0; index < tags.Count; index++)
            draft.SetVariantHideTags(index, ScriptString(
                index < lines.Length ? lines[index] : null));
    }

    private static void ApplyNoteTrackMap(WeaponDraft draft, string key, string value)
    {
        bool sound = key == "notetrackSoundMap";
        IReadOnlyList<WeaponNoteTrackMapEntry> rows = sound
            ? draft.Definition!.NoteTrackMaps.SoundMappings
            : draft.Definition!.NoteTrackMaps.RumbleMappings;
        RequireMaterialized(rows.Count, WeaponDef.NoteTrackMapCount, key);
        string[] lines = SplitLines(value, WeaponDef.NoteTrackMapCount, key);
        for (int index = 0; index < rows.Count; index++)
        {
            string? left = null;
            string? right = null;
            if (index < lines.Length)
            {
                string[] pair = lines[index].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (pair.Length != 2 || pair.Any(part => part.Any(char.IsWhiteSpace)))
                    throw new InvalidDataException($"Weapon field '{key}' row {index + 1} requires a key and value.");
                left = pair[0];
                right = pair[1];
            }
            var entry = new WeaponNoteTrackMapEntry
            {
                Key = ScriptString(left),
                Value = ScriptString(right)
            };
            if (sound)
                draft.SetDefinitionNoteTrackMapsSoundMappings(index, entry);
            else
                draft.SetDefinitionNoteTrackMapsRumbleMappings(index, entry);
        }
    }

    private static string[] SplitLines(string value, int maximum, string key)
    {
        if (value.Length == 0)
            return [];
        string[] lines = value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length > maximum || lines.Any(line => line.Length == 0))
            throw new InvalidDataException($"Weapon field '{key}' has invalid or too many rows.");
        return lines;
    }

    private static ScriptStringReference ScriptString(string? text) =>
        new(0, text, ScriptStringHandle.Null, default);

    private static WeaponSoundAliasField WithSoundName(
        WeaponSoundAliasField current, string? name) => new()
    {
        Pointer = current.Pointer,
        ValuePointer = current.ValuePointer,
        Name = name
    };

    private static void RequireMaterialized(int count, int expected, string key)
    {
        if (count != expected)
            throw new InvalidDataException(
                $"Weapon field '{key}' cannot populate an absent native table.");
    }
}
