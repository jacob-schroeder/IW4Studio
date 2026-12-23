using System.Globalization;

namespace IW4.Studio.Desktop.Editors.Inspector;

internal static class InspectorNumericText
{
    internal static bool TryParseFiniteFloat(string input, out float value) =>
        float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        float.IsFinite(value);

    internal static string FormatFloat(float value, string format = "G9") =>
        value.ToString(format, CultureInfo.InvariantCulture);
}
