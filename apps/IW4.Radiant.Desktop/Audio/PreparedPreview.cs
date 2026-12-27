using IW4.Desktop.Audio;
using IW4.Radiant.Desktop.MapSource;
using IW4.Game.Assets.Sound;

namespace IW4.Radiant.Desktop.Audio;

/// <summary>Cached PCM and mutable PS3 alias-selection history; playback values are chosen per cue.</summary>
internal sealed class PreparedPreview(PreparedVariant[] variants, string? error)
{
    private readonly SoundAliasPicker _picker = new(variants.Select(variant => variant.Alias));
    internal string? Error { get; } = error;
    internal long DecodedBytes { get; set; }

    internal static void Validate(IEnumerable<SndAlias> aliases)
    {
        SoundAliasPicker.Validate(aliases);
        foreach (SndAlias alias in aliases)
        {
            if (alias.Flags.UsesFullDryLevel || alias.Flags.UsesNoWetLevel)
                throw new InvalidDataException("This alias requests dry/wet gain unsupported by the preview.");
            if (!float.IsFinite(alias.VolumeMin) || !float.IsFinite(alias.VolumeMax) ||
                alias.VolumeMin < 0 || alias.VolumeMax < alias.VolumeMin ||
                !float.IsFinite(alias.PitchMin) || !float.IsFinite(alias.PitchMax) ||
                alias.PitchMin <= 0 || alias.PitchMax < alias.PitchMin)
                throw new InvalidDataException("Preview requires valid volume and pitch ranges.");
            if (!string.IsNullOrEmpty(alias.ChainAliasName) &&
                (alias.Flags.PlaybackType != SndAliasPlaybackType.Stream || alias.SoundFiles[0].Streamed is null))
                throw new InvalidDataException("Chain preview currently requires a streamed source; loaded-sample chain dispatch is not yet recovered.");
        }
    }

    internal List<PreparedSelection> Select(SoundPreviewRandom random, SoundEmitterSettings? settings,
        PreparedVariant? chainingFrom = null)
    {
        if (Error is not null) throw new InvalidDataException(Error);
        var selected = new List<PreparedSelection>();
        SelectInto(selected, random, settings, 0, chainingFrom);
        return selected;
    }

    private void SelectInto(List<PreparedSelection> selected, SoundPreviewRandom random,
        SoundEmitterSettings? settings, int depth, PreparedVariant? chainingFrom = null)
    {
        int index = _picker.Select(random);
        PreparedVariant variant = variants[index];
        // PS3 0x0033E528 checks the newly picked alias pointer, rather than just its name.
        if (ReferenceEquals(variant, chainingFrom)) return;
        SndAlias alias = variant.Alias;
        // PS3 start 0x0033CC60 uses independent draws, including for a secondary alias.
        float volume = alias.VolumeMin + (alias.VolumeMax - alias.VolumeMin) * random.NextValue();
        float pitch = alias.PitchMin + (alias.PitchMax - alias.PitchMin) * random.NextValue();
        SoundEmitterPlayback profile = (settings ?? new SoundEmitterSettings()).Resolve(alias, volume, pitch,
            spatial: settings is not null);
        double fraction = random.StartFraction(alias, alias.SoundFiles[0].Loaded?.LoadedSound);
        selected.Add(new PreparedSelection(variant, profile, variant.Sound.StartFrame(fraction)));
        if (variant.Secondary is { } secondary && depth + 1 < 11)
            secondary.SelectInto(selected, random, settings, depth + 1);
    }
}

internal sealed record PreparedVariant(SndAlias Alias, PreparedSound Sound)
{
    internal PreparedPreview? Secondary { get; set; }
    internal PreparedPreview? Chain { get; set; }
}

internal sealed record PreparedSelection(PreparedVariant Variant, SoundEmitterPlayback Profile, int StartFrame);
