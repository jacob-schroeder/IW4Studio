using IW4.Game.Assets.Fx;

namespace IW4.Render.EditorPreview;

internal static class FxPreviewRandom
{
    // default_mp.elf 0x135E6C-0x135EB8 uses the effect seed and a byte sequence for trails.
    // Other elements include their spawn time in the base seed.
    internal static int SequenceSeed(long baseSeed, long sequence)
    {
        const int period = 479;
        long result = (baseSeed + 296L * (byte)sequence) % period;
        return (int)(result < 0 ? result + period : result);
    }

    // The editors use a deterministic hash in place of the game's random table.
    internal static uint Mix(uint value)
    {
        value ^= value >> 16;
        value *= 0x7feb352du;
        value ^= value >> 15;
        value *= 0x846ca68bu;
        return value ^ (value >> 16);
    }

    // 0x15E9EC..0x15EA10 samples an inclusive integer range. Truncating
    // amplitude * random would prevent a 0..1 element from ever spawning.
    internal static int SampleIntRange(int value, int amplitude, float random)
    {
        if (amplitude <= 0) return value;
        long addition = Math.Min(amplitude, (long)((amplitude + 1d) * random));
        return (int)Math.Min(int.MaxValue, value + addition);
    }

    internal static int Maximum(FxIntRange range) =>
        (int)Math.Min(int.MaxValue, (long)range.Base + Math.Max(0, range.Amplitude));

    internal static float SampleRange(float value, float amplitude, float random) => value + amplitude * random;

    internal static float Random(uint seed, uint channel) =>
        (Mix(seed ^ (channel * 0x9e3779b9u)) >> 8) * (1f / 16777216f);
}
