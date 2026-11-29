using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Radiant.Desktop.Materials;

internal sealed record Cod4TextureBinding(string Role, byte Semantic, string? ImageName,
    MaterialSamplerState SamplerState, MaterialSource? Image);

internal sealed record Cod4ConstantBinding(string Name, Vector4 Literal);

internal sealed record Cod4RawSettings(byte AtlasRows, byte AtlasColumns, float MaxDeformMove,
    byte DeformFlags, byte Usage, ushort ToolFlags, uint Locale, ushort AutoTexScaleWidth,
    ushort AutoTexScaleHeight, float TessSize, uint SurfaceFlags, uint Contents);

/// <summary>Converts the verified CoD4 opaque world profile to PS3 IW4 source JSON.</summary>
internal sealed class Cod4MaterialConversion
{
    internal const string SourceTechnique = "l_sm_r0c0n0s0";
    private const string TargetTechnique = "cod4/w_l_sm_r0c0n0s0";
    private (JsonObject Recipe, MaterialSurfaceState State)? _profile;

    internal byte[] CreateMaterial(MaterialSource source, string targetName,
        Func<string, TextureSemantic, bool, MaterialSource, string> resolveImageName)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(resolveImageName);
        source = source.GameMaterial ?? source;
        string name = source.Name;
        if (source.Cod4SourcePath is null || source.Cod4Settings is not { } settings)
            throw new InvalidDataException($"Material '{name}' has no CoD4 MaterialRaw source.");
        if (!string.Equals(source.Cod4StoredName, name, StringComparison.OrdinalIgnoreCase) &&
            (source.Cod4StoredName is null ||
             !name.EndsWith("/" + source.Cod4StoredName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"CoD4 material '{name}' stores a different name '{source.Cod4StoredName}'.");
        if (string.IsNullOrWhiteSpace(targetName) ||
            !targetName.StartsWith("w/", StringComparison.Ordinal) &&
            !targetName.Contains("/w/", StringComparison.Ordinal))
            throw new NotSupportedException($"CoD4 material '{name}' requires a world (w/) target name.");
        if (source.TechniqueSet != SourceTechnique)
            throw new NotSupportedException($"CoD4 material '{name}' uses technique '{source.TechniqueSet}'; conversion supports only '{SourceTechnique}'.");
        if (source.GameFlags != (MaterialGameFlags.HasLightmap | MaterialGameFlags.HasReflection))
            throw new NotSupportedException($"CoD4 material '{name}' has game flags 0x{(byte)source.GameFlags:X2}; the opaque profile requires 0x12.");
        if (source.Surface.SortKey != 4)
            throw new NotSupportedException($"CoD4 material '{name}' has sort key {source.Surface.SortKey}; the opaque profile requires 4.");
        if (source.IsSky || source.IsWater)
            throw new NotSupportedException($"CoD4 material '{name}' is a sky or water material; this profile is opaque world geometry.");
        if (settings.AtlasRows != 1 || settings.AtlasColumns != 1)
            throw new NotSupportedException($"CoD4 material '{name}' has a {settings.AtlasRows}x{settings.AtlasColumns} texture atlas; this profile requires 1x1.");
        if (!float.IsFinite(settings.MaxDeformMove) || settings.MaxDeformMove != 0 || settings.DeformFlags != 0)
            throw new NotSupportedException($"CoD4 material '{name}' has vertex deformation; this profile does not convert deformation.");
        if (!float.IsFinite(settings.TessSize) || settings.TessSize != 0)
            throw new NotSupportedException($"CoD4 material '{name}' has tessellation size {settings.TessSize}; this profile does not convert tessellation.");
        if (settings.Contents != 1)
            throw new NotSupportedException($"CoD4 material '{name}' has collision contents 0x{settings.Contents:X8}; this profile requires solid world contents.");
        if (settings.SurfaceFlags != (uint)source.GetCollisionSurfaceFlags())
            throw new NotSupportedException($"CoD4 material '{name}' has collision surface flags 0x{settings.SurfaceFlags:X8} that the IW4 world profile cannot preserve.");
        // Usage, tool flags, locale, and auto texture scale are source-editor metadata.
        // Compiled faces already carry texture coordinates; none changes the material shader.

        (JsonObject recipe, MaterialSurfaceState profile) = Profile();
        MaterialSurfaceState raw = source.Surface;
        RequireState(raw.BlendOperation == profile.BlendOperation && raw.Source == profile.Source &&
            raw.Destination == profile.Destination, "blend state");
        RequireState(raw.AlphaTest == profile.AlphaTest, "alpha test");
        RequireState(raw.DepthWrite == profile.DepthWrite && raw.DepthTest == profile.DepthTest, "depth state");
        RequireState(raw.CullFace == profile.CullFace, "cull state");
        RequireState(raw.PolygonOffset == profile.PolygonOffset, "polygon offset");

        var textures = new Dictionary<string, Cod4TextureBinding>(StringComparer.Ordinal);
        foreach (Cod4TextureBinding binding in source.Cod4Textures)
        {
            if (binding.Role is not ("colorMap" or "normalMap" or "specularMap"))
                throw new NotSupportedException($"CoD4 material '{name}' uses unsupported texture role '{binding.Role}'.");
            TextureSemantic expected = Semantic(binding.Role);
            if (binding.Semantic != (byte)expected)
                throw new NotSupportedException($"CoD4 material '{name}' has {binding.Role} semantic {binding.Semantic}; expected {(byte)expected}.");
            if (string.IsNullOrWhiteSpace(binding.ImageName) || binding.ImageName == MaterialSource.BuiltInWhiteImage)
                throw new InvalidDataException($"CoD4 material '{name}' has no game image name for {binding.Role}.");
            if (binding.Image is null ||
                !File.Exists(binding.Image.ImagePath) && binding.Image.IwdPath is null)
                throw new FileNotFoundException($"CoD4 material '{name}' game image '{binding.ImageName}' for {binding.Role} is unavailable.");
            _ = Sampler(binding.SamplerState);
            if (!textures.TryAdd(binding.Role, binding))
                throw new NotSupportedException($"CoD4 material '{name}' has duplicate {binding.Role} bindings.");
        }
        foreach (string role in new[] { "colorMap", "normalMap", "specularMap" })
            if (!textures.ContainsKey(role))
                throw new InvalidDataException($"CoD4 material '{name}' is missing its {role} game binding.");

        var constants = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        foreach (Cod4ConstantBinding constant in source.Cod4Constants)
        {
            if (constant.Name is not ("envMapParms" or "colorTint"))
                throw new NotSupportedException($"CoD4 material '{name}' uses unsupported constant '{constant.Name}'.");
            Vector4 value = constant.Literal;
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) ||
                !float.IsFinite(value.Z) || !float.IsFinite(value.W))
                throw new InvalidDataException($"CoD4 material '{name}' has nonfinite {constant.Name} values.");
            if (!constants.TryAdd(constant.Name, value))
                throw new InvalidDataException($"CoD4 material '{name}' has duplicate {constant.Name} constants.");
        }
        foreach (string constant in new[] { "envMapParms", "colorTint" })
            if (!constants.ContainsKey(constant))
                throw new InvalidDataException($"CoD4 material '{name}' is missing its {constant} constant.");

        JsonObject converted = (JsonObject)recipe.DeepClone();
        converted.Remove("_conversionSrgbReads");
        converted["surfaceTypeBits"] = (uint)source.SurfaceTypeBits;
        (converted["_native"]?.AsObject() ?? throw new InvalidDataException("PS3 conversion profile has no native header."))["hashIndex"] = 0;
        foreach (JsonNode? row in (converted["textures"]?.AsArray() ?? throw new InvalidDataException("PS3 conversion profile has no textures.")))
        {
            JsonObject texture = row?.AsObject() ?? throw new InvalidDataException("PS3 conversion profile has an empty texture.");
            string role = texture["name"]?.GetValue<string>() ?? throw new InvalidDataException("PS3 conversion profile has an unnamed texture.");
            Cod4TextureBinding binding = textures[role];
            bool srgb = recipe["_conversionSrgbReads"]?[role]?.GetValue<bool>() ??
                throw new InvalidDataException($"PS3 conversion profile has no {role} color-space setting.");
            string imageName = resolveImageName(binding.ImageName ?? throw new InvalidDataException($"CoD4 material '{name}' has no {role} image name."),
                Semantic(role), srgb, binding.Image ?? throw new InvalidDataException($"CoD4 material '{name}' has no {role} image source."));
            if (string.IsNullOrWhiteSpace(imageName))
                throw new InvalidDataException($"CoD4 material '{name}' produced no IW4 image name for {role}.");
            texture["image"] = imageName;
            texture["samplerState"] = Sampler(binding.SamplerState);
        }
        foreach (JsonNode? row in (converted["constants"]?.AsArray() ?? throw new InvalidDataException("PS3 conversion profile has no constants.")))
        {
            JsonObject constant = row?.AsObject() ?? throw new InvalidDataException("PS3 conversion profile has an empty constant.");
            string constantName = constant["name"]?.GetValue<string>() ?? throw new InvalidDataException("PS3 conversion profile has an unnamed constant.");
            Vector4 value = constants[constantName];
            constant["literal"] = new JsonArray(JsonValue.Create(value.X), JsonValue.Create(value.Y),
                JsonValue.Create(value.Z), JsonValue.Create(value.W));
        }
        return JsonSerializer.SerializeToUtf8Bytes(converted, new JsonSerializerOptions { WriteIndented = true });

        void RequireState(bool matches, string field)
        {
            if (!matches)
                throw new NotSupportedException($"CoD4 material '{name}' has {field} outside the verified PS3 opaque world profile.");
        }
    }

    private (JsonObject Recipe, MaterialSurfaceState State) Profile()
    {
        if (_profile is { } cached) return cached;
        // PS3 profile: MW2/raw/materials/w/ch_floor_tile03.json and
        // MW2/raw/techsets/w_l_sm_r0c0n0s0.techset.json. The role/state input
        // is source_refs/cod4-sdk/raw/materials/me_brick_02. The bundled recipe
        // replaces donor image references; the packager loads the real PS3 graph.
        string path = Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3",
            "conversion_profiles", "opaque_world_r0c0n0s0.json");
        JsonObject recipe = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ??
            throw new InvalidDataException($"PS3 conversion profile '{path}' is empty.");
        if (recipe["techniqueSet"]?.GetValue<string>() != TargetTechnique)
            throw new InvalidDataException($"PS3 conversion profile '{path}' has the wrong technique set.");
        MaterialSurfaceState state = MaterialSurfaceState.Read(JsonSerializer.SerializeToElement(recipe));
        if (state.TechniqueType != MaterialTechniqueType.Lit || state.SortKey != 1)
            throw new InvalidDataException($"PS3 conversion profile '{path}' has the wrong lit state.");
        _profile = (recipe, state);
        return (recipe, state);
    }

    private static TextureSemantic Semantic(string role) => role switch
    {
        "colorMap" => TextureSemantic.ColorMap,
        "normalMap" => TextureSemantic.NormalMap,
        "specularMap" => TextureSemantic.SpecularMap,
        _ => throw new NotSupportedException($"Unsupported CoD4 texture role '{role}'.")
    };

    private static JsonObject Sampler(MaterialSamplerState value)
    {
        string filter = (value & MaterialSamplerState.FilterMask) switch
        {
            MaterialSamplerState.FilterDisabled => "disabled",
            MaterialSamplerState.FilterNearest => "nearest",
            MaterialSamplerState.FilterLinear => "linear",
            MaterialSamplerState.FilterAnisotropic2X => "aniso2x",
            MaterialSamplerState.FilterAnisotropic4X => "aniso4x",
            _ => throw new NotSupportedException($"Unsupported CoD4 sampler filter 0x{(byte)value:X2}.")
        };
        string mip = (value & MaterialSamplerState.MipMapMask) switch
        {
            MaterialSamplerState.MipMapDisabled => "disabled",
            MaterialSamplerState.MipMapNearest => "nearest",
            MaterialSamplerState.MipMapLinear => "linear",
            _ => throw new NotSupportedException($"Unsupported CoD4 sampler mip filter 0x{(byte)value:X2}.")
        };
        return new JsonObject
        {
            ["clampU"] = (value & MaterialSamplerState.ClampU) != 0,
            ["clampV"] = (value & MaterialSamplerState.ClampV) != 0,
            ["clampW"] = (value & MaterialSamplerState.ClampW) != 0,
            ["filter"] = filter, ["mipMap"] = mip
        };
    }
}
