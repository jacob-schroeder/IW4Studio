namespace IW4.Render.EditorPreview;

/// <summary>Reads the literal startup preset selected by a generated campaign fog table.</summary>
internal static class MapRenderNamedFog
{
    // Stock maps/_utility.gsc fog_set_changes forwards these fields in
    // setExpFog order. The call's transition overrides ent.transitionTime.
    private static readonly string[] Parameters =
    [
        "startDist", "halfwayDist", "red", "green", "blue", "maxOpacity", "transitionTime",
        "sunRed", "sunGreen", "sunBlue", "sunDir", "sunBeginFadeAngle", "sunEndFadeAngle", "normalFogScale"
    ];

    internal static bool TryRead(string table, string commands, out string[] fields, out string? visionName)
    {
        fields = [];
        visionName = null;
        if (!MapRenderCreateArtLexer.TryReadCalls(commands, "vision_set_fog_changes", out var jointCalls) ||
            !MapRenderCreateArtLexer.TryReadCalls(commands, "fog_set_changes", out var fogCalls))
            return false;
        bool joint = jointCalls.Count > 0;
        if ((joint && fogCalls.Count > 0) ||
            !MapRenderCreateArtLexer.TryReadSelection(joint ? jointCalls : fogCalls, out string name, out string transition))
            return false;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool selected = false;
        foreach (ReadOnlySpan<char> line in table.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> statement = line.Trim();
            int separator = statement.IndexOf('=');
            if (separator < 0 || !statement.EndsWith(";"))
                continue;
            ReadOnlySpan<char> key = statement[..separator].Trim();
            ReadOnlySpan<char> value = statement[(separator + 1)..^1].Trim();
            if (key.Equals("ent", StringComparison.OrdinalIgnoreCase))
            {
                if (selected)
                    break;
                int open = value.IndexOf('(');
                if (open < 0 || !value.EndsWith(")"))
                    continue;
                ReadOnlySpan<char> factory = value[..open].TrimEnd();
                bool jointPreset = factory.Equals(@"maps\_utility::create_vision_set_fog", StringComparison.OrdinalIgnoreCase);
                if (!jointPreset && (joint ||
                    !factory.Equals(@"maps\_utility::create_fog", StringComparison.OrdinalIgnoreCase)))
                    continue;
                selected = MapRenderCreateArtLexer.TryReadName(value[(open + 1)..^1], out string preset) &&
                    preset == name;
            }
            else if (selected && key.StartsWith("ent.", StringComparison.OrdinalIgnoreCase))
            {
                values[key[4..].ToString()] = value.ToString();
            }
        }

        if (!selected)
            return false;
        values["transitionTime"] = transition;
        int count = values.ContainsKey("sunRed") ? Parameters.Length : 7;
        fields = new string[count];
        for (int index = 0; index < count; index++)
        {
            if (!values.TryGetValue(Parameters[index], out string? value))
                return false;
            fields[index] = value;
        }
        visionName = joint ? name : null;
        return true;
    }
}
