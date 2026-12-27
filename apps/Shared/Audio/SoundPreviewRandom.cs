using IW4.Game.Assets.Sound;

namespace IW4.Desktop.Audio;

/// <summary>Native selection and value RNGs with independent editor seeds, retained across preview requests.</summary>
internal sealed class SoundPreviewRandom
{
    private uint _variantSeed = (uint)Random.Shared.NextInt64(1L << 32);
    private uint _valueSeed = (uint)Random.Shared.NextInt64(1L << 32);
    private readonly uint[] _ring = new uint[32];
    private uint _feedback;

    internal SoundPreviewRandom()
    {
        // PS3 0x004AA298 initializes the value RNG with eight warmups and 32 ring entries.
        for (int i = 0; i < 8; i++) AdvanceValue();
        for (int i = 0; i < _ring.Length; i++) _ring[i] = AdvanceValue();
        _feedback = _ring[^1];
    }

    internal int NextVariant()
    {
        _variantSeed = unchecked(_variantSeed * 0x343FD + 0x269EC3);
        return (int)((_variantSeed >> 16) & 0x7FFF);
    }

    internal float NextValue()
    {
        uint next = AdvanceValue();
        int slot = (int)(_feedback & 31);
        _feedback = _ring[slot];
        _ring[slot] = next;
        // PS3 0x002594E0 converts to binary32 before scaling; rounding may produce exactly 1.
        return (float)(_feedback & 0x3FFFFFFF) * (1f / 1073741824f);
    }

    internal double StartFraction(SndAlias alias, LoadedSound? loaded)
    {
        if (!alias.Flags.UsesRandomStartPosition) return 0;

        float fraction = NextValue();
        // PS3 0x00338260 passes a fraction directly to stream setup. Use the same
        // fallback for sources without loaded-sample timing metadata.
        if (loaded is not { DurationMilliseconds: > 0 })
            return Math.Min(fraction, float.BitDecrement(1));

        // PS3 0x003025D0 rounds milliseconds, clears the low byte, then seeks
        // by entry index. The decoded equivalent uses the same share of PCM frames.
        int duration = loaded.DurationMilliseconds;
        int offset = (int)MathF.FusedMultiplyAdd(duration, fraction, 0.5f) & ~0xff;
        int entries = loaded.SeekTableCount;
        if (entries == 0) return Math.Min(offset, duration - 1) / (double)duration;
        int index = Math.Min((int)(offset / (float)duration * entries), entries - 1);
        return index / (double)entries;
    }

    private uint AdvanceValue() => _valueSeed = unchecked(_valueSeed * 0x19660D + 0x3C6EF35F);
}
