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

    private uint AdvanceValue() => _valueSeed = unchecked(_valueSeed * 0x19660D + 0x3C6EF35F);
}
