namespace IW4.Formats;

internal static class AssetNamePart
{
    internal static string Sanitize(string? value, string fallback, int maximumLength)
    {
        string result = new((value ?? string.Empty)
            .Select(character => character is >= 'a' and <= 'z' or
                >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'
                    ? char.ToLowerInvariant(character)
                    : '_')
            .ToArray());
        result = result.Trim('_');
        if (result.Length == 0)
            result = fallback;
        return result.Length <= maximumLength ? result : result[..maximumLength];
    }
}
