using System.Reflection;
using IW4.Game.Assets;
using IW4.Game.Assets.Weapon;
using IW4.Game.Math;
using IW4.Game.Pointers;
using IW4.Game.ScriptStrings;
using XString = IW4.Game.Pointers.XPointer<string>;

namespace IW4.Studio.Documents;

// A detached, lossless copy of one existing weapon. Only changed semantic
// cells shed their imported pointer provenance.
public sealed partial class WeaponDraft
{
    private WeaponAsset _asset;
    public bool HasDefinition { get; private set; }
    public WeaponVariantDef Variant => _asset.Variant;
    public WeaponDef? Definition => Variant.Definition;

    internal WeaponDraft(WeaponAsset source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(source.Variant);
        (_asset, HasDefinition) = (WeaponGraph.Copy(source), source.Variant.Definition is not null);
    }

    private WeaponDraft(WeaponDraft source)
    {
        ArgumentNullException.ThrowIfNull(source);
        (_asset, HasDefinition) = (source.ToAsset(), source.HasDefinition);
    }

    internal WeaponDraft Clone() => Copy();
    internal WeaponAsset ToAsset() => WeaponGraph.Copy(_asset);
    public WeaponDraft Copy() => new(this);

    public void ReplaceWith(WeaponDraft source)
    {
        ArgumentNullException.ThrowIfNull(source);
        (_asset, HasDefinition) = (source.ToAsset(), source.HasDefinition);
    }

    private WeaponDef RequireDefinition() =>
        Definition ?? throw new InvalidOperationException("The Weapon has no nested definition.");

    private static bool StringEquals(string? left, string? right) => left == right;
    private static string? NormalizeName(string? value) => value?.Replace('\\', '/').ToLowerInvariant();

    private static bool ProviderEquals(BaseAsset? left, BaseAsset? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.SerializedAssetType != right.SerializedAssetType) return false;
        return NormalizeName(left.SerializedAssetName) == NormalizeName(right.SerializedAssetName);
    }

    private static ScriptStringReference PreserveScriptString(ScriptStringReference current, ScriptStringReference value) =>
        current.Text == value.Text ? current : new(0, value.Text, ScriptStringHandle.Null, default);

    private static XPointer<T> ProviderPointerIfUnchanged<T>(T? current, T? value, XPointer<T> pointer) where T : BaseAsset =>
        ProviderEquals(current, value) ? pointer : default;
    private static XString XStringIfUnchanged(string? current, string? value, XString pointer) =>
        current == value ? pointer : default;

    private static IReadOnlyList<T> CopyList<T>(IReadOnlyList<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Array.AsReadOnly<T>([..source]);
    }

    private static IReadOnlyList<T> MapCells<T>(int count, Func<int, T> build)
    {
        T[] cells = new T[count];
        for (int i = 0; i != count; ++i) cells[i] = build(i);
        return Array.AsReadOnly(cells);
    }

    private static IReadOnlyList<ScriptStringReference> PreserveScriptStrings(
        IReadOnlyList<ScriptStringReference> current, IReadOnlyList<ScriptStringReference> values) =>
        MapCells(values.Count, i => PreserveScriptString(current[i], values[i]));

    private static IReadOnlyList<WeaponNoteTrackMapEntry> SanitizeNoteTrackMappings(
        IReadOnlyList<WeaponNoteTrackMapEntry> current, IReadOnlyList<WeaponNoteTrackMapEntry> values) =>
        MapCells(values.Count, i => new WeaponNoteTrackMapEntry
        {
            Key = PreserveScriptString(current[i].Key, values[i].Key),
            Value = PreserveScriptString(current[i].Value, values[i].Value)
        });

    private static IReadOnlyList<XPointer<T>> PreserveProviderPointers<T>(IReadOnlyList<T?> current,
        IReadOnlyList<T?> values, IReadOnlyList<XPointer<T>> pointers) where T : BaseAsset =>
        MapCells(values.Count, i => ProviderEquals(current[i], values[i]) ? pointers[i] : default);

    private static IReadOnlyList<XString> PreserveXStringPointers(IReadOnlyList<string?> current,
        IReadOnlyList<string?> values, IReadOnlyList<XString> pointers) =>
        MapCells(values.Count, i => XStringIfUnchanged(current[i], values[i], pointers[i]));

    private static WeaponSoundAliasField SanitizeSoundAlias(WeaponSoundAliasField current, WeaponSoundAliasField value) =>
        new()
        {
            Name = value.Name,
            Pointer = current.Name == value.Name ? current.Pointer : default,
            ValuePointer = current.Name == value.Name ? current.ValuePointer : default
        };

    private static IReadOnlyList<WeaponSoundAliasField> SanitizeSoundAliases(
        IReadOnlyList<WeaponSoundAliasField> current, IReadOnlyList<WeaponSoundAliasField> values) =>
        MapCells(values.Count, i => SanitizeSoundAlias(current[i], values[i]));

    private sealed record WeaponMember(string Name, Type Type, Func<object, object?> Read, Action<object, object?> Write);

    private static class Members<T>
    {
        private const BindingFlags Visible = BindingFlags.Instance | BindingFlags.Public;

        internal static readonly Dictionary<string, WeaponMember> All = typeof(T).GetProperties(Visible)
            .Where(property => property.CanRead && property.SetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0)
            .Select(property => new WeaponMember(property.Name, property.PropertyType, property.GetValue, property.SetValue))
            .Concat(typeof(T).GetFields(Visible).Where(field => !field.IsInitOnly)
                .Select(field => new WeaponMember(field.Name, field.FieldType, field.GetValue, field.SetValue)))
            .ToDictionary(member => member.Name);

        internal static readonly (WeaponMember Member, WeaponMember? Target, bool Retain)[] Layout =
            All.Values.Select(Classify).ToArray();

        private static (WeaponMember, WeaponMember?, bool) Classify(WeaponMember member)
        {
            string name = member.Name;
            if (!name.EndsWith("Pointer", StringComparison.Ordinal))
            {
                bool keep = name is nameof(WeaponDef.Offset) or nameof(WeaponTailFlags.ReservedPadding) ||
                    typeof(T) == typeof(WeaponVariantDef) && name is (nameof(WeaponVariantDef.InternalName) or
                        nameof(WeaponVariantDef.Padding73) or nameof(WeaponVariantDef.AiVsAiAccuracyGraphKnotCount)
                        or nameof(WeaponVariantDef.AiVsPlayerAccuracyGraphKnotCount));
                return (member, null, keep);
            }
            // A sound's outer and inner pointers both describe the same text.
            var key = name.EndsWith("ValuePointer", StringComparison.Ordinal) ? name[..^12] : name[..^7];
            var target = All.GetValueOrDefault(key);
            if (name == nameof(WeaponVariantDef.DefinitionPointer) || target != null &&
                target.Type != typeof(string) && !typeof(BaseAsset).IsAssignableFrom(target.Type)) target = null;
            return (member, target, true);
        }
    }

    private static T Rebase<T>(T before, T edit, params ReadOnlySpan<(string Name, object? Value)> owned)
    {
        object result = Activator.CreateInstance(typeof(T), nonPublic: true)!;
        object old = before!, input = edit!;
        foreach (var (member, target, retain) in Members<T>.Layout)
        {
            if (target != null)
            {
                var left = target.Read(old);
                var right = target.Read(input);
                if (target.Type == typeof(string) ? !Equals(left, right)
                    : !ProviderEquals((BaseAsset?)left, (BaseAsset?)right))
                {
                    member.Write(result, null);
                    continue;
                }
            }
            var next = member.Read(retain ? old : input);
            if (member.Type == typeof(WeaponSoundAliasField))
                next = SanitizeSoundAlias((WeaponSoundAliasField)member.Read(old)!, (WeaponSoundAliasField)next!);
            member.Write(result, next);
        }
        foreach (var (name, replacement) in owned) Members<T>.All[name].Write(result, replacement);
        return (T)result;
    }

    public void SetVariantValues(WeaponVariantDef value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var old = Variant;
        if (old.InternalName != value.InternalName) throw new InvalidOperationException("Weapon identity is read-only.");
        void Fixed<T>(Func<WeaponVariantDef, IReadOnlyList<T>> select) =>
            EnsureSameCount(select(old), select(value), nameof(value));
        Fixed(variant => variant.HideTags);
        Fixed(variant => variant.AnimationNamePointers);
        Fixed(variant => variant.AnimationNames);
        Fixed(variant => variant.AiVsAiAccuracyGraphKnots);
        Fixed(variant => variant.AiVsPlayerAccuracyGraphKnots);
        WeaponFiniteMutation.Ensure(old, value, nameof(value));

        var updated = Rebase(old, value,
            (nameof(value.Definition), old.Definition is { } nested ? WeaponGraph.Copy(nested) : null),
            (nameof(value.HideTags), PreserveScriptStrings(old.HideTags, value.HideTags)),
            (nameof(value.AnimationNames), CopyList(value.AnimationNames)),
            (nameof(value.AnimationNamePointers), PreserveXStringPointers(old.AnimationNames, value.AnimationNames, old.AnimationNamePointers)),
            (nameof(value.AiVsAiAccuracyGraphKnots), CopyList(value.AiVsAiAccuracyGraphKnots)),
            (nameof(value.AiVsPlayerAccuracyGraphKnots), CopyList(value.AiVsPlayerAccuracyGraphKnots)));
        _asset = new() { Variant = updated };
    }

    private static WeaponVariantDef CopyVariantWithDefinition(WeaponVariantDef value, WeaponDef definition,
        bool? replaceAccuracyGraph = null, IReadOnlyList<Vec2>? graph = null, string? graphName = null)
    {
        ushort count = replaceAccuracyGraph.HasValue ? checked((ushort)(graph?.Count ?? 0)) : default;
        var result = Rebase(value, value,
            (nameof(value.Definition), definition),
            (nameof(value.HideTags), CopyList(value.HideTags)),
            (nameof(value.AnimationNames), CopyList(value.AnimationNames)),
            (nameof(value.AnimationNamePointers), CopyList(value.AnimationNamePointers)),
            (nameof(value.AiVsAiAccuracyGraphKnots), CopyList(replaceAccuracyGraph == true ? graph ?? [] : value.AiVsAiAccuracyGraphKnots)),
            (nameof(value.AiVsPlayerAccuracyGraphKnots), CopyList(replaceAccuracyGraph == false ? graph ?? [] : value.AiVsPlayerAccuracyGraphKnots)));
        if (replaceAccuracyGraph is bool isAiVsAi)
        {
            var fields = Members<WeaponVariantDef>.All;
            var pointer = graphName == null ? default : new XPointer<Vec2[]>(-1);
            fields[isAiVsAi ? nameof(value.AiVsAiAccuracyGraphKnotCount) : nameof(value.AiVsPlayerAccuracyGraphKnotCount)]
                .Write(result, count);
            fields[isAiVsAi ? nameof(value.AiVsAiAccuracyGraphKnotsPointer) : nameof(value.AiVsPlayerAccuracyGraphKnotsPointer)]
                .Write(result, pointer);
        }
        return result;
    }

    private static void EnsureSameCount<T>(IReadOnlyList<T> current, IReadOnlyList<T> value, string parameterName)
    {
        if (current.Count == value.Count) return;
        throw new ArgumentException("Weapon fixed collection shapes cannot be resized.", parameterName);
    }

    private static void EnsureDefinitionCollectionShapes(WeaponDef current, WeaponDef value)
    {
        void Fixed<T>(Func<WeaponDef, IReadOnlyList<T>> select) =>
            EnsureSameCount(select(current), select(value), nameof(value));
        Fixed(weapon => weapon.GunModelPointers);
        Fixed(weapon => weapon.GunModels);
        Fixed(weapon => weapon.RightHandAnimationNamePointers);
        Fixed(weapon => weapon.RightHandAnimationNames);
        Fixed(weapon => weapon.LeftHandAnimationNamePointers);
        Fixed(weapon => weapon.LeftHandAnimationNames);
        Fixed(weapon => weapon.BounceSounds);
        Fixed(weapon => weapon.WorldGunModelPointers);
        Fixed(weapon => weapon.WorldGunModels);
        Fixed(weapon => weapon.Projectile.ParallelBounce);
        Fixed(weapon => weapon.Projectile.PerpendicularBounce);
        Fixed(weapon => weapon.Accuracy.OriginalAiVsAiGraphKnots);
        Fixed(weapon => weapon.Accuracy.OriginalAiVsPlayerGraphKnots);
        Fixed(weapon => weapon.LocationDamageMultipliers);
        Fixed(weapon => weapon.Turret.BarrelSpinUpSounds);
        Fixed(weapon => weapon.Turret.BarrelSpinDownSounds);
        Fixed(weapon => weapon.NoteTrackMaps.SoundMappings);
        Fixed(weapon => weapon.NoteTrackMaps.RumbleMappings);
    }

    public void SetDefinitionValues(WeaponDef value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var old = RequireDefinition();
        if (value.WeaponType != old.WeaponType && !Enum.IsDefined(value.WeaponType))
            throw new ArgumentOutOfRangeException(nameof(value), "Weapon type is not supported for authoring.");
        EnsureDefinitionCollectionShapes(old, value);
        WeaponFiniteMutation.Ensure(old, value, nameof(value));

        var next = Rebase(old, value,
            (nameof(value.GunModels), CopyList(value.GunModels)),
            (nameof(value.GunModelPointers), PreserveProviderPointers(old.GunModels, value.GunModels, old.GunModelPointers)),
            (nameof(value.WorldGunModels), CopyList(value.WorldGunModels)),
            (nameof(value.WorldGunModelPointers), PreserveProviderPointers(old.WorldGunModels, value.WorldGunModels, old.WorldGunModelPointers)),
            (nameof(value.LeftHandAnimationNames), CopyList(value.LeftHandAnimationNames)),
            (nameof(value.RightHandAnimationNames), CopyList(value.RightHandAnimationNames)),
            (nameof(value.LeftHandAnimationNamePointers), PreserveXStringPointers(old.LeftHandAnimationNames,
                value.LeftHandAnimationNames, old.LeftHandAnimationNamePointers)),
            (nameof(value.RightHandAnimationNamePointers), PreserveXStringPointers(old.RightHandAnimationNames,
                value.RightHandAnimationNames, old.RightHandAnimationNamePointers)),
            (nameof(value.LocationDamageMultipliers), CopyList(value.LocationDamageMultipliers)),
            (nameof(value.NoteTrackMaps), SanitizeNoteTracks(old.NoteTrackMaps, value.NoteTrackMaps)),
            (nameof(value.BounceSounds), SanitizeSoundAliases(old.BounceSounds, value.BounceSounds)),
            (nameof(value.PrimarySounds), SanitizePrimarySounds(old.PrimarySounds, value.PrimarySounds)),
            (nameof(value.MissileConeSound), SanitizeMissile(old.MissileConeSound, value.MissileConeSound)),
            (nameof(value.FlashEffects), SanitizeFlashEffects(old.FlashEffects, value.FlashEffects)),
            (nameof(value.ShellEjectEffects), SanitizeShellEjectEffects(old.ShellEjectEffects, value.ShellEjectEffects)),
            (nameof(value.Reticle), SanitizeReticle(old.Reticle, value.Reticle)),
            (nameof(value.Icons), SanitizeIcons(old.Icons, value.Icons)),
            (nameof(value.Ammo), SanitizeAmmo(old.Ammo, value.Ammo)),
            (nameof(value.Overlay), SanitizeOverlay(old.Overlay, value.Overlay)),
            (nameof(value.Projectile), SanitizeProjectile(old.Projectile, value.Projectile)),
            (nameof(value.Accuracy), SanitizeAccuracy(old.Accuracy, value.Accuracy)),
            (nameof(value.Hints), SanitizeHints(old.Hints, value.Hints)),
            (nameof(value.Rumble), SanitizeRumble(old.Rumble, value.Rumble)),
            (nameof(value.Turret), SanitizeTurret(old.Turret, value.Turret)),
            (nameof(value.TailFlags), PreserveTailPadding(old.TailFlags, value.TailFlags)),
            (nameof(value.ViewMovement), WeaponGraph.Copy(value.ViewMovement)),
            (nameof(value.PositionalMovement), WeaponGraph.Copy(value.PositionalMovement)),
            (nameof(value.Timing), WeaponGraph.Copy(value.Timing)),
            (nameof(value.AimMovementTuning), WeaponGraph.Copy(value.AimMovementTuning)),
            (nameof(value.AdsViewAndSpread), WeaponGraph.Copy(value.AdsViewAndSpread)),
            (nameof(value.Physics), WeaponGraph.Copy(value.Physics)),
            (nameof(value.TurnSpeedAndRange), WeaponGraph.Copy(value.TurnSpeedAndRange)));

        _asset = new() { Variant = CopyVariantWithDefinition(Variant, next) };
    }

    private static WeaponNoteTrackMaps SanitizeNoteTracks(WeaponNoteTrackMaps current, WeaponNoteTrackMaps value) =>
        Rebase(current, value,
            (nameof(value.SoundMappings), SanitizeNoteTrackMappings(current.SoundMappings, value.SoundMappings)),
            (nameof(value.RumbleMappings), SanitizeNoteTrackMappings(current.RumbleMappings, value.RumbleMappings)));

    private static WeaponAccuracyFields SanitizeAccuracy(WeaponAccuracyFields current, WeaponAccuracyFields value) =>
        Rebase(current, value,
            (nameof(value.OriginalAiVsAiGraphKnots), CopyList(value.OriginalAiVsAiGraphKnots)),
            (nameof(value.OriginalAiVsPlayerGraphKnots), CopyList(value.OriginalAiVsPlayerGraphKnots)));

    private static WeaponProjectileFields SanitizeProjectile(WeaponProjectileFields current, WeaponProjectileFields value) =>
        Rebase(current, value,
            (nameof(value.GunKickAndDistance), WeaponGraph.Copy(value.GunKickAndDistance)),
            (nameof(value.ParallelBounce), CopyList(value.ParallelBounce)),
            (nameof(value.PerpendicularBounce), CopyList(value.PerpendicularBounce)));

    private static WeaponTurretFields SanitizeTurret(WeaponTurretFields current, WeaponTurretFields value) =>
        Rebase(current, value,
            (nameof(value.BarrelSpinUpSounds), SanitizeSoundAliases(current.BarrelSpinUpSounds, value.BarrelSpinUpSounds)),
            (nameof(value.BarrelSpinDownSounds), SanitizeSoundAliases(current.BarrelSpinDownSounds, value.BarrelSpinDownSounds)));

    private static WeaponFlashEffectFields SanitizeFlashEffects(WeaponFlashEffectFields current, WeaponFlashEffectFields value) =>
        Rebase(current, value);
    private static WeaponShellEjectEffectFields SanitizeShellEjectEffects(WeaponShellEjectEffectFields current, WeaponShellEjectEffectFields value) =>
        Rebase(current, value);
    private static WeaponPrimarySoundFields SanitizePrimarySounds(WeaponPrimarySoundFields current, WeaponPrimarySoundFields value) =>
        Rebase(current, value);
    private static WeaponIconPointers SanitizeIcons(WeaponIconPointers current, WeaponIconPointers value) => Rebase(current, value);
    private static WeaponAmmoFields SanitizeAmmo(WeaponAmmoFields current, WeaponAmmoFields value) => Rebase(current, value);
    private static WeaponReticleFields SanitizeReticle(WeaponReticleFields current, WeaponReticleFields value) => Rebase(current, value);
    private static WeaponOverlayFields SanitizeOverlay(WeaponOverlayFields current, WeaponOverlayFields value) => Rebase(current, value);
    private static WeaponHintFields SanitizeHints(WeaponHintFields current, WeaponHintFields value) => Rebase(current, value);
    private static WeaponRumbleFields SanitizeRumble(WeaponRumbleFields current, WeaponRumbleFields value) => Rebase(current, value);
    private static WeaponMissileConeSoundFields SanitizeMissile(WeaponMissileConeSoundFields current, WeaponMissileConeSoundFields value) =>
        Rebase(current, value);
    private static WeaponTailFlags PreserveTailPadding(WeaponTailFlags current, WeaponTailFlags value) => Rebase(current, value);
}
