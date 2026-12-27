using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace IW4.Render.SceneBuilding;

// default_mp.elf 0x3B17C-0x3B784 reads these generated FX RawFiles on the client.
internal static class MapFxScriptReader
{
    internal const int MaximumScriptBytes = 0x18000;
    internal const float DefaultDelaySeconds = -15;
    private static readonly Regex Registration = new(
        "level\\._effect\\s*\\[\\s*\"(?<id>[^\"]+)\"\\s*\\]\\s*=\\s*loadfx\\s*\\(\\s*\"(?<asset>[^\"]+)\"",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Start = new(
        "\\bcreate(?<kind>OneshotEffect|LoopSound|LoopEffect|Exploder)\\s*\\(", RegexOptions.CultureInvariant);
    private static readonly Regex Field = new(
        "\\bent\\.v\\s*\\[\\s*\"(?<key>[^\"]+)\"\\s*\\]\\s*=\\s*(?<value>[^;]+);",
        RegexOptions.CultureInvariant);

    internal static string MapName(string? worldName)
    {
        string name = worldName?.Replace('\\', '/').Split('/').LastOrDefault() ?? string.Empty;
        int extension = name.IndexOf('.');
        if (extension >= 0) name = name[..extension];
        return name.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) &&
            name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
                ? name : string.Empty;
    }

    internal static IReadOnlyDictionary<string, string> ReadRegistrations(string script, Action<string> warning,
        bool multiplayer = true)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Registration.Matches(script))
        {
            string id = match.Groups["id"].Value;
            string asset = match.Groups["asset"].Value;
            if (multiplayer && !names.ContainsKey(id) && names.Count == 32)
            {
                warning($"FX registration '{id}' exceeds the native 32-entry limit.");
                continue;
            }
            if (names.TryGetValue(id, out string? previous) && previous != asset)
                warning($"FX registration '{id}' is remapped from '{previous}' to '{asset}'.");
            names[id] = asset;
        }
        return names;
    }

    internal static IEnumerable<MapFxScriptPlacement> ReadPlacements(string script, Action<string> warning,
        bool multiplayer = true)
    {
        int effectIndex = 0, soundIndex = 0;
        MapFxScriptPlacement? current = null;
        foreach (string raw in script.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            Match start = Start.Match(line);
            if (start.Success)
            {
                if (current is { } completed) yield return completed;
                // Even a constructor the MP client doesn't play ends the preceding ent.v block.
                var kind = Enum.Parse<MapFxScriptKind>(start.Groups["kind"].ValueSpan);
                current = multiplayer && kind is MapFxScriptKind.LoopEffect or MapFxScriptKind.Exploder
                    ? null
                    : new MapFxScriptPlacement(kind, kind == MapFxScriptKind.LoopSound ? soundIndex++ : effectIndex++);
                continue;
            }
            if (current is not { } placement) continue;
            Match field = Field.Match(line);
            if (!field.Success) continue;
            string value = field.Groups["value"].Value.Trim();
            switch (field.Groups["key"].Value)
            {
                case "fxid":
                    current = placement with { EffectId = ReadString(value) };
                    break;
                case "exploder":
                    current = placement with { Exploder = ReadString(value) ?? value };
                    break;
                case "flag":
                    current = placement with { Flag = ReadString(value) };
                    break;
                case "soundalias":
                    string? soundAlias = ReadString(value);
                    current = placement with { SoundAlias = soundAlias == "nil" ? null : soundAlias };
                    break;
                case "origin":
                    if (TryVector(value, out Vector3 position)) current = placement with { Origin = position };
                    break;
                case "angles":
                    if (TryVector(value, out Vector3 angles)) current = placement with { Angles = angles };
                    break;
                case "delay":
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) &&
                        float.IsFinite(seconds) && seconds * 1000f is >= int.MinValue and <= int.MaxValue)
                    {
                        if (placement.DelaySeconds.HasValue) current = placement with { DelaySeconds = seconds };
                    }
                    else
                    {
                        current = placement with { DelaySeconds = null };
                        int index = placement.IsLoopSound ? effectIndex : placement.Index;
                        warning($"FX placement {index} has invalid delay '{value}'.");
                    }
                    break;
            }
        }
        if (current is { } last) yield return last;
    }

    private static string? ReadString(string text) =>
        text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : null;

    private static bool TryVector(string text, out Vector3 value)
    {
        value = default;
        if (text.Length < 5 || text[0] != '(' || text[^1] != ')') return false;
        string[] fields = text[1..^1].Split(',');
        if (fields.Length != 3 ||
            !float.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
        value = new Vector3(x, y, z);
        return true;
    }
}
