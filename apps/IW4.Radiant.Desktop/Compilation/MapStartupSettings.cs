using System.Text.Json;
using IW4.Formats.SourceFormat.Gsc;

namespace IW4.Radiant.Desktop.Compilation;

internal sealed class MapStartupSettings
{
    public string[] Models { get; init; } = [];
    public string[] Materials { get; init; } = [];
    public string[] Effects { get; init; } = [];
    public string[] Sounds { get; init; } = [];
    public Dictionary<string, string> LocalizedText { get; init; } = [];
    public bool CompactPlayerPrecache { get; init; }
    public string[] Scripts { get; init; } = [];
    public string? BeforeLoad { get; init; }
    public string? AfterTeams { get; init; }

    internal void Validate()
    {
        foreach (string name in Models.Concat(Materials).Concat(Effects).Concat(Sounds).Concat(Scripts))
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(part => part is "" or "." or ".."))
                throw new JsonException($"Expected a relative asset or script name. Found '{name}'.");
        if (Scripts.Any(path => !path.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase)))
            throw new JsonException("Startup scripts must be .gsc files relative to the map.");
        if (LocalizedText.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)))
            throw new JsonException("Localized text requires a key and a value.");
        foreach (string? function in new[] { BeforeLoad, AfterTeams })
        {
            if (function is null) continue;
            if (Scripts.Length == 0 || function.Length == 0 || char.IsAsciiDigit(function[0]) ||
                function.Any(character => character != '_' && !char.IsAsciiLetterOrDigit(character)))
                throw new JsonException("Startup callbacks require a function name and at least one script.");
        }
    }

    internal MapStartupHooks? ReadHooks(string sourcePath)
    {
        if (Scripts.Length == 0) return null;
        string directory = Path.GetDirectoryName(sourcePath) ??
            throw new InvalidDataException("Save the map before loading startup scripts.");
        var sources = new List<string>();
        foreach (string script in Scripts)
        {
            string path = directory;
            foreach (string part in script.Split('/'))
            {
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Startup script '{script}' must stay in the map directory.");
            }
            string source = File.ReadAllText(path);
            if (source.Any(character => !char.IsAscii(character) || character == '\0'))
                throw new InvalidDataException($"Startup script '{script}' requires ASCII text.");
            sources.Add(source.ReplaceLineEndings("\r\n"));
        }
        return new MapStartupHooks(BeforeLoad, AfterTeams, string.Join("\r\n", sources));
    }
}
