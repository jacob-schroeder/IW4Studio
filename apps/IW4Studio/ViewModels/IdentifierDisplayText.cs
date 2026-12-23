using System.Text;

namespace IW4.Studio.Desktop.ViewModels;

internal static class IdentifierDisplayText
{
    internal static string Format(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        var result = new StringBuilder(value.Length + 8);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (index > 0 &&
                char.IsUpper(current) &&
                (char.IsLower(value[index - 1]) ||
                 index + 1 < value.Length && char.IsLower(value[index + 1])))
            {
                result.Append(' ');
            }

            result.Append(current);
        }

        return result.ToString();
    }
}
