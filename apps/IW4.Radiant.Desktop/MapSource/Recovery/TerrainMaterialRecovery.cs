using System.Text.Json;
using System.Text.Json.Nodes;
using IW4.Formats.SourceFormat;
using IW4.Formats.SourceFormat.Image;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// The compiled l_sm material owns the bindings. The xstrings name the
// original layers, which need not exist as standalone materials in the zone.
internal sealed class TerrainMaterialRecovery(string rawDirectory)
{
    private const string NoSpecular = "recovered_no_specular";
    private readonly string _materialRoot = Path.Combine(rawDirectory, "materials");
    private Dictionary<string, JsonObject>? _templates;
    private bool _wroteNoSpecular;

    internal string[] Resolve(string materialName)
    {
        if (!materialName.StartsWith('*') || materialName.Contains('/') || materialName.Contains('\\')) return [];
        string relativePath = MaterialExchange.GetSourcePath(materialName);
        string stem = Path.GetFileNameWithoutExtension(relativePath);
        string path = Path.Combine(rawDirectory, relativePath);
        if (!SafeStem(stem) || !File.Exists(path)) return [];

        JsonObject generated = Read(path);
        if (generated["_native"]?["xstrings"] is not JsonArray names || names.Count is < 2 or > 3 ||
            generated["techniqueSet"]?.GetValue<string>() is not { } technique ||
            generated["textures"] is not JsonArray textures || generated["constants"] is not JsonArray constants)
            return [];
        string[] parts = technique.Split('_');
        if (parts.Length != names.Count + 2 || parts[0] != "l" || parts[1] != "sm") return [];

        var result = new string[names.Count];
        var pending = new List<(string RelativePath, Action<Stream> Write)>();
        bool needsNoSpecular = false;
        for (int slot = 0; slot < names.Count; slot++)
        {
            string? template = TemplateTechnique(parts[slot + 2], slot);
            if (template is null || names[slot]?.GetValue<string>() is not { } name ||
                !name.StartsWith("w/", StringComparison.Ordinal) || !SafeStem(name[2..])) return [];

            string prefix = template.StartsWith("wc_", StringComparison.Ordinal) ? "wc/" : "w/";
            string originalName = prefix + name[2..];
            JsonObject? original = FindMaterial(originalName);
            JsonObject? stock = original?["techniqueSet"]?.GetValue<string>() == template
                ? original : Templates().GetValueOrDefault(template);
            if (stock is null) return [];

            var layer = stock.DeepClone().AsObject();
            if (!BindLayer(layer, textures, constants, slot, ref needsNoSpecular)) return [];
            layer["sortKey"] = (byte)(slot switch
            {
                0 => MaterialSortKey.Opaque,
                1 => MaterialSortKey.DecalBottom1,
                _ => MaterialSortKey.DecalBottom2
            });
            // A composite can carry a union of surface types. A colliding
            // single-material patch can encode only one of them.
            layer["surfaceTypeBits"] = SingleSurfaceType(original) ??
                SingleSurfaceType(FindMaterial((prefix == "w/" ? "wc/" : "w/") + name[2..])) ??
                (slot == 0 ? SingleSurfaceType(generated) : null) ?? 0;
            if (JsonNode.DeepEquals(original, layer))
            {
                result[slot] = originalName;
                continue;
            }

            // Share equivalent definitions across stacks, but keep different
            // bindings and draw orders independently editable.
            string target = prefix + "recovered/" + name[2..] + (slot == 0 ? "" : $"_layer{slot}");
            JsonObject? existing = FindMaterial(target);
            if (existing is not null && !JsonNode.DeepEquals(existing, layer))
            {
                target += stem;
                existing = FindMaterial(target);
            }
            if (existing is null)
                pending.Add((MaterialExchange.GetSourcePath(target), stream => Write(stream, layer)));
            else if (!JsonNode.DeepEquals(existing, layer)) return [];
            result[slot] = target;
        }

        if (needsNoSpecular && !_wroteNoSpecular)
        {
            // Color-only decals have no specular response. The standalone
            // wc_l_sm blend technique still requires a bound specular map.
            var black = Iwi6NativeImageCompiler.CompileMipChain(NoSpecular, [0, 0, 0, 0], Iwi6Format.Rgba,
                Iwi6Flags.NoPicMip | Iwi6Flags.NoMipMaps, 1, 1, 1, TextureSemantic.SpecularMap, false);
            new ImageExchange().UnlinkNative(rawDirectory, black.Image);
            _wroteNoSpecular = true;
        }
        if (pending.Count > 0) new SourceOutput(rawDirectory).WriteBinaryBatch(pending);
        return result;
    }

    private static string? TemplateTechnique(string part, int slot)
    {
        if (part.Length < 4 || part[1] != '0' + slot || part[2] != 'c' || part[3] != '0' + slot) return null;
        return (slot, part[0]) switch
        {
            (0, 'r') when part.Contains("q0", StringComparison.Ordinal) => "w_l_sm_r0c0q0n0sf0",
            (0, 'r') when part.Contains("sf0", StringComparison.Ordinal) => "w_l_sm_r0c0n0sf0",
            (0, 'r') => "w_l_sm_r0c0n0s0",
            (> 0, 'b') when part.Contains("sf", StringComparison.Ordinal) => "wc_l_sm_b0c0n0sf0",
            (> 0, 'b') => "wc_l_sm_b0c0n0s0",
            (> 0, 'm') => "wc_unlit_multiply_lin",
            (1, 't') => "w_l_sm_t0c0p0",
            _ => null
        };
    }

    private bool BindLayer(JsonObject layer, JsonArray textures, JsonArray constants, int slot, ref bool needsNoSpecular)
    {
        if (layer["textures"] is not JsonArray maps || layer["constants"] is not JsonArray parameters) return false;
        string suffix = slot == 0 ? "" : slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < maps.Count; i++)
        {
            if (maps[i] is not JsonObject binding || binding["name"]?.GetValue<string>() is not { } role) return false;
            var source = Binding(textures, role, suffix);
            if (source?["image"] is not null)
            {
                maps[i] = source;
                continue;
            }
            if (slot == 0) return false;
            if (role == "specularMap")
            {
                if (!_wroteNoSpecular && File.Exists(Path.Combine(rawDirectory, "images", NoSpecular + ".image.json")))
                    return false;
                binding["image"] = NoSpecular;
                needsNoSpecular = true;
            }
            else if (role == "normalMap" && File.Exists(Path.Combine(rawDirectory, "images", "$identitynormalmap.image.json")))
                binding["image"] = "$identitynormalmap";
            else return false;
        }
        for (int i = 0; i < parameters.Count; i++)
        {
            if (parameters[i] is not JsonObject parameter || parameter["name"]?.GetValue<string>() is not { } role)
                return false;
            var source = Binding(constants, role, suffix);
            if (source is not null) parameters[i] = source;
            else if (role == "envMapParms") parameter["literal"] = new JsonArray(0, 0, 0, 0);
            else return false;
        }
        // The stock alpha technique has no detail sampler. Keep both values
        // in source so Radiant can preview the original detail normal.
        if (slot > 0 && Binding(textures, "detailMap", suffix) is { } detail &&
            Binding(constants, "detailScale", suffix) is { } scale)
        {
            maps.Add(detail);
            parameters.Insert(0, scale);
        }
        return true;
    }

    private static JsonObject? Binding(JsonArray bindings, string role, string suffix)
    {
        string name = role + suffix;
        uint hash = MaterialExchange.HashSourcePropertyName(name);
        foreach (var source in bindings.OfType<JsonObject>())
        {
            if (source["name"]?.GetValue<string>() != name && source["nameHash"]?.GetValue<uint>() != hash) continue;
            var copy = source.DeepClone().AsObject();
            copy.Remove("nameStart");
            copy.Remove("nameEnd");
            copy.Remove("nameHash");
            copy["name"] = role;
            return copy;
        }
        return null;
    }

    private Dictionary<string, JsonObject> Templates()
    {
        if (_templates is not null) return _templates;
        _templates = new(StringComparer.Ordinal);
        foreach (string directory in new[] { "w", "wc" })
        {
            string path = Path.Combine(_materialRoot, directory);
            if (!Directory.Exists(path)) continue;
            foreach (string file in Directory.EnumerateFiles(path, "*.json").Order(StringComparer.Ordinal))
            {
                JsonObject material = Read(file);
                if (material["techniqueSet"]?.GetValue<string>() is { } technique)
                    _templates.TryAdd(technique, material);
            }
        }
        return _templates;
    }

    private JsonObject? FindMaterial(string name)
    {
        string path = Path.Combine(_materialRoot, name + ".json");
        return File.Exists(path) ? Read(path) : null;
    }

    private static uint? SingleSurfaceType(JsonObject? material)
    {
        uint bits = material?["surfaceTypeBits"]?.GetValue<uint>() ?? 0;
        return bits != 0 && (bits & (bits - 1)) == 0 ? bits : null;
    }

    private static bool SafeStem(string name) =>
        name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path)) as JsonObject ??
        throw new InvalidDataException($"Material '{path}' is not a JSON object.");

    private static void Write(Stream stream, JsonObject definition)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, IndentSize = 4 });
        definition.WriteTo(writer);
    }
}
