using IW4.Game.Assets.Sound;

namespace IW4.Desktop.Audio;

internal sealed class SoundAliasPicker
{
    private readonly SndAlias[] _aliases;
    private readonly int[] _sequences;

    internal SoundAliasPicker(IEnumerable<SndAlias> aliases)
    {
        _aliases = aliases.ToArray();
        _sequences = _aliases.Select(alias => alias.Sequence).ToArray();
    }

    internal static void Validate(IEnumerable<SndAlias> aliases)
    {
        float total = 0;
        foreach (SndAlias alias in aliases)
        {
            total += alias.Probability;
            if (!float.IsFinite(alias.Probability) || alias.Probability < 0 ||
                !float.IsFinite(total) || total > float.MaxValue / 32768)
                throw new InvalidDataException("Preview requires finite, nonnegative variant probabilities.");
            if (alias.Sequence == int.MaxValue)
                throw new InvalidDataException("Variant sequence overflow is not supported by the preview.");
        }
    }

    internal int Select(SoundPreviewRandom random)
    {
        if (_aliases.Length == 0) throw new InvalidDataException("This alias has no variants to preview.");
        // PS3 picker 0x00261128: weighted reservoir selection, then a retry excluding the newest sequence group.
        int index = 0;
        int maximumSequence = _sequences[0];
        float total = _aliases[0].Probability;
        for (int candidate = 1; candidate < _aliases.Length; candidate++)
        {
            float weight = _aliases[candidate].Probability;
            total += weight;
            if (total * random.NextVariant() < weight * 32768) index = candidate;
            maximumSequence = Math.Max(maximumSequence, _sequences[candidate]);
        }
        if (_aliases.Length > 2 && _sequences[index] == maximumSequence)
        {
            total = 0;
            for (int candidate = 0; candidate < _aliases.Length; candidate++)
            {
                if (_sequences[candidate] == maximumSequence) continue;
                float weight = _aliases[candidate].Probability;
                total += weight;
                if (total * random.NextVariant() < weight * 32768) index = candidate;
            }
        }
        if (maximumSequence == int.MaxValue)
            throw new InvalidDataException("Variant sequence overflow is not supported by the preview.");
        _sequences[index] = maximumSequence + 1;
        return index;
    }
}
