using Avalonia.Media;

namespace IW4.Studio.Desktop.Editors.Inspector;

public readonly record struct InspectorColorValue(
    float Red,
    float Green,
    float Blue,
    float Alpha)
{
    internal bool IsFinite => float.IsFinite(Red) && float.IsFinite(Green) &&
        float.IsFinite(Blue) && float.IsFinite(Alpha);

    internal byte AlphaByte => ToByte(Alpha);

    internal Color ToColor(bool includeAlpha) => Color.FromArgb(
        includeAlpha ? AlphaByte : byte.MaxValue,
        ToByte(Red), ToByte(Green), ToByte(Blue));

    private static byte ToByte(float value) =>
        !float.IsFinite(value)
            ? (byte)0
            : (byte)Math.Round(
                Math.Clamp(value, 0f, 1f) * byte.MaxValue,
                MidpointRounding.AwayFromZero);
}
