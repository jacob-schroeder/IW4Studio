using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Radiant.Desktop.Materials;

internal static class MaterialCatalog
{
    private const string EditorSuffix = "_editor";
    private static readonly string[] ImageExtensions = [".dds", ".png", ".jpg", ".jpeg", ".bmp", ".iwi"];
    private const MaterialSamplerState ImagePreviewSampler = MaterialSamplerState.FilterLinear | MaterialSamplerState.MipMapLinear;

    internal static (Dictionary<string, MaterialSource> Materials, int Unsupported) Read(string root, bool includeUnavailable = false)
    {
        root = NormalizeRoot(root);

        string? materialRoot = Directory.Exists(Path.Combine(root, "materials")) ? Path.Combine(root, "materials") :
            Path.GetFileName(root).Equals("materials", StringComparison.OrdinalIgnoreCase) ? root : null;
        string imageRoot = Directory.Exists(Path.Combine(root, "images")) ? Path.Combine(root, "images") :
            materialRoot == root ? Path.Combine(Path.GetDirectoryName(root) ?? root, "images") : root;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        var loosePcImages = new Dictionary<string, (string ImagePath, string? IwdPath)>(StringComparer.OrdinalIgnoreCase);
        bool hasLooseImageRoot = Directory.Exists(Path.Combine(root, "images"));
        if (Directory.Exists(imageRoot))
            foreach (string path in Directory.EnumerateFiles(imageRoot, "*", options)
                         .Where(path => ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                         .OrderBy(path => Array.FindIndex(ImageExtensions, extension =>
                             extension.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase)))
                         .ThenBy(path => path, StringComparer.Ordinal))
            {
                string name = Path.ChangeExtension(Path.GetRelativePath(imageRoot, path), null).Replace('\\', '/');
                images.TryAdd(name, path);
                if (hasLooseImageRoot && Path.GetExtension(path).Equals(".iwi", StringComparison.OrdinalIgnoreCase))
                    loosePcImages.TryAdd(name, (path, null));
            }
        if (materialRoot is null)
            return (Ordered(images.ToDictionary(pair => pair.Key,
                pair => new MaterialSource(pair.Key, pair.Value, false, ImagePreviewSampler), StringComparer.Ordinal)), 0);

        string[] materialFiles = Directory.EnumerateFiles(materialRoot, "*", options)
            .Order(StringComparer.Ordinal).ToArray();
        string[] jsonFiles = materialFiles.Where(path => Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)).ToArray();
        var materials = new Dictionary<string, MaterialSource>(StringComparer.Ordinal);
        int unsupported = 0;
        foreach (string path in jsonFiles)
        {
            string name = Path.ChangeExtension(Path.GetRelativePath(materialRoot, path), null).Replace('\\', '/');
            (string? colorMap, bool isSky, MaterialWater? water, Vector4 waterColor, Vector4 envMapParms, Vector3 colorTint,
                MaterialSamplerState samplerState, MaterialSurfaceState surface, MaterialGameFlags gameFlags,
                MaterialSurfaceTypeBits surfaceTypeBits, string techniqueSet) material;
            MaterialSource? waterFallback;
            (MaterialSource? Normal, MaterialSource? Specular, MaterialSource? Detail, Vector2 DetailScale) previewMaps;
            try { material = ReadMaterial(path, name, imageRoot, out waterFallback, out previewMaps); }
            catch (Exception exception) when (exception is NotSupportedException ||
                includeUnavailable && exception is IOException or InvalidDataException or JsonException)
            {
                unsupported++;
                if (includeUnavailable)
                    materials[name] = new MaterialSource(name, "", false, ImagePreviewSampler)
                        { PreviewDefinitionAvailable = false, SourceDirectory = root, CatalogIssue = exception.Message };
                continue;
            }
            var (colorMap, isSky, water, waterColor, envMapParms, colorTint, samplerState, surface, gameFlags, surfaceTypeBits, techniqueSet) = material;
            bool hasSource = false;
            string? image = colorMap is null ? null : ResolveImage(colorMap, out hasSource);
            if (image is not null || hasSource || isSky || water is not null || includeUnavailable)
            {
                materials[name] = new MaterialSource(name, image ?? "", isSky, samplerState)
                {
                    SourceDirectory = root,
                    SourceImage = hasSource && water is null && colorMap is not null
                        ? (Path.GetDirectoryName(imageRoot) ?? imageRoot, colorMap) : null,
                    Water = water, WaterFallback = waterFallback, WaterColor = waterColor, EnvMapParms = envMapParms, ColorTint = colorTint,
                    Surface = surface, GameFlags = gameFlags,
                    SurfaceTypeBits = surfaceTypeBits, TechniqueSet = techniqueSet,
                    NormalMap = previewMaps.Normal, SpecularMap = previewMaps.Specular,
                    DetailMap = previewMaps.Detail, DetailScale = previewMaps.DetailScale,
                    OceanFoamImagePath = water is null ? "" : ResolveImage(WaterMaterialAuthoring.OceanFoamImageName, out _) ?? ""
                };
            }
        }
        string[] pcMaterialFiles = materialFiles.Where(path => Path.GetExtension(path).Length == 0).ToArray();
        var pcPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in pcMaterialFiles)
            pcPaths.TryAdd(Path.GetRelativePath(materialRoot, path).Replace('\\', '/'), path);
        var pcImages = pcMaterialFiles.Length == 0
            ? new Dictionary<string, (string ImagePath, string? IwdPath)>(StringComparer.OrdinalIgnoreCase)
            : IndexPcImages(root, options, loosePcImages);
        foreach (string path in pcMaterialFiles)
        {
            string name = Path.GetRelativePath(materialRoot, path).Replace('\\', '/');
            if (name.EndsWith(EditorSuffix, StringComparison.OrdinalIgnoreCase) &&
                pcPaths.TryGetValue(name[..(name.Length - EditorSuffix.Length)], out string? basePath) &&
                PcMaterialReader.UsesEditorMaterial(basePath))
                continue;
            if (materials.ContainsKey(name)) continue;
            try
            {
                pcPaths.TryGetValue(name + EditorSuffix, out string? editorPath);
                MaterialSource material = PcMaterialReader.Read(path, name,
                    imageName => ResolvePcImage(imageName, pcImages), editorPath);
                if (material.PreviewDefinitionAvailable || includeUnavailable)
                    materials[name] = material with { SourceDirectory = root };
            }
            catch (Exception exception) when (exception is NotSupportedException ||
                includeUnavailable && exception is IOException or InvalidDataException)
            {
                unsupported++;
                if (includeUnavailable)
                    materials[name] = new MaterialSource(name, "", false, ImagePreviewSampler)
                        { PreviewDefinitionAvailable = false, SourceDirectory = root, Cod4SourcePath = path, CatalogIssue = exception.Message };
            }
        }
        return (Ordered(materials), unsupported);

        string? ResolveImage(string assetName, out bool hasSource)
        {
            string candidate = assetName.Replace('*', '_').Replace('\\', '/');
            string fullPath = Path.GetFullPath(Path.Combine(imageRoot, candidate));
            string prefix = Path.TrimEndingDirectorySeparator(imageRoot) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!fullPath.StartsWith(prefix, comparison))
                throw new InvalidDataException($"Image reference '{assetName}' must remain inside '{imageRoot}'.");
            string name = Path.GetRelativePath(imageRoot, fullPath).Replace('\\', '/');
            hasSource = File.Exists(fullPath + ".image.json");
            return images.GetValueOrDefault(name);
        }
    }

    internal static string NormalizeRoot(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Asset folder '{root}' does not exist.");
        string raw = Path.Combine(root, "raw");
        if (!Directory.Exists(Path.Combine(root, "materials")) && !Directory.Exists(Path.Combine(root, "xmodel")) &&
            (Directory.Exists(Path.Combine(raw, "materials")) || Directory.Exists(Path.Combine(raw, "xmodel"))))
            return raw;
        string selectedName = Path.GetFileName(root);
        if (Directory.GetParent(root) is { } parent &&
            ((selectedName.Equals("images", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(parent.FullName, "materials"))) ||
             selectedName.Equals("materials", StringComparison.OrdinalIgnoreCase)))
            root = parent.FullName;

        return root;
    }

    internal static MaterialSource? ReadOne(string root, string name)
    {
        if (!Directory.Exists(root) || string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) ||
            name.Split('/').Any(part => part is "" or "." or "..") || name.Contains('\\'))
            return null;
        root = NormalizeRoot(root);
        string materialPath = Path.Combine(root, "materials", $"{name}.json");
        if (!File.Exists(materialPath))
        {
            string pcPath = Path.Combine(root, "materials", name);
            if (!File.Exists(pcPath)) return null;
            string editorPath = pcPath + EditorSuffix;
            MaterialSource pcMaterial = PcMaterialReader.Read(pcPath, name,
                CreatePcImageResolver(root), File.Exists(editorPath) ? editorPath : null);
            return pcMaterial.PreviewDefinitionAvailable ? pcMaterial with { SourceDirectory = root } : null;
        }
        var (colorMap, isSky, water, waterColor, envMapParms, colorTint, samplerState, surface, gameFlags,
            surfaceTypeBits, techniqueSet) = ReadMaterial(materialPath, name, Path.Combine(root, "images"),
            out var waterFallback, out var previewMaps);
        bool hasSource = false;
        string? imagePath = colorMap is null ? null : ResolveImage(colorMap, out hasSource);
        if (imagePath is null && !hasSource && !isSky && water is null) return null;
        return new MaterialSource(name, imagePath ?? "", isSky, samplerState)
        {
            SourceDirectory = root,
            SourceImage = hasSource && water is null && colorMap is not null ? (root, colorMap) : null,
            Water = water, WaterFallback = waterFallback, WaterColor = waterColor, EnvMapParms = envMapParms, ColorTint = colorTint, Surface = surface,
            GameFlags = gameFlags, SurfaceTypeBits = surfaceTypeBits, TechniqueSet = techniqueSet,
            NormalMap = previewMaps.Normal, SpecularMap = previewMaps.Specular,
            DetailMap = previewMaps.Detail, DetailScale = previewMaps.DetailScale,
            OceanFoamImagePath = water is null ? "" : ResolveImage(WaterMaterialAuthoring.OceanFoamImageName, out _) ?? ""
        };

        string? ResolveImage(string assetName, out bool hasSource)
        {
            hasSource = false;
            string candidate = assetName.Replace('*', '_').Replace('\\', '/');
            if (Path.IsPathRooted(candidate) || candidate.Split('/').Any(part => part is "" or "." or ".."))
                return null;
            string image = Path.Combine(root, "images", candidate);
            hasSource = File.Exists(image + ".image.json");
            return ImageExtensions.Select(extension => image + extension).FirstOrDefault(File.Exists);
        }
    }

    private static Dictionary<string, MaterialSource> Ordered(Dictionary<string, MaterialSource> values) =>
        values.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    internal static Func<string, (string ImagePath, string? IwdPath)?> CreatePcImageResolver(string root)
    {
        var images = IndexPcImages(root, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        });
        return name => ResolvePcImage(name, images);
    }

    private static Dictionary<string, (string ImagePath, string? IwdPath)> IndexPcImages(
        string root, EnumerationOptions options,
        Dictionary<string, (string ImagePath, string? IwdPath)>? looseImages = null)
    {
        var images = looseImages ?? new Dictionary<string, (string ImagePath, string? IwdPath)>(StringComparer.OrdinalIgnoreCase);
        string imageRoot = Path.Combine(root, "images");
        if (looseImages is null && Directory.Exists(imageRoot))
            foreach (string image in Directory.EnumerateFiles(imageRoot, "*", options)
                         .Where(path => Path.GetExtension(path).Equals(".iwi", StringComparison.OrdinalIgnoreCase))
                         .Order(StringComparer.Ordinal))
            {
                string name = Path.ChangeExtension(Path.GetRelativePath(imageRoot, image), null).Replace('\\', '/');
                images.TryAdd(name, (image, null));
            }

        string mainRoot = Path.Combine(Directory.GetParent(root)?.FullName ?? root, "main");
        if (!Directory.Exists(mainRoot)) return images;
        foreach (string iwdPath in Directory.EnumerateFiles(mainRoot, "*", SearchOption.TopDirectoryOnly)
                     .Where(path => Path.GetExtension(path).Equals(".iwd", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(iwdPath);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string entryName = entry.FullName.Replace('\\', '/');
                if (!entryName.StartsWith("images/", StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetExtension(entryName).Equals(".iwi", StringComparison.OrdinalIgnoreCase))
                    continue;
                string relative = entryName["images/".Length..];
                if (relative.Split('/').Any(part => part is "" or "." or "..")) continue;
                string name = Path.ChangeExtension(relative, null);
                images.TryAdd(name, (entry.FullName, iwdPath));
            }
        }
        return images;
    }

    private static (string ImagePath, string? IwdPath)? ResolvePcImage(string imageName,
        IReadOnlyDictionary<string, (string ImagePath, string? IwdPath)> images)
    {
        string relative = imageName.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Split('/').Any(part => part is "" or "." or ".."))
            return null;
        return images.TryGetValue(relative, out var image) ? image : null;
    }

    private static (MaterialSource? Normal, MaterialSource? Specular, MaterialSource? Detail, Vector2 DetailScale)
        ReadPreviewMaps(JsonElement root, string materialName, string imageRoot, string techniqueSet)
    {
        if (Path.GetFileName(techniqueSet) is not ("wc_l_sm_r0c0n0sf0" or "wc_l_sm_r0c0q0n0s0p0" or
            "wc_l_sm_r0c0n0s0" or "wc_l_sm_b0c0n0s0" or "wc_l_sm_b0c0n0sf0" or
            "w_l_sm_r0c0n0s0" or "w_l_sm_r0c0n0sf0" or "w_l_sm_r0c0q0n0sf0"))
            return (null, null, null, Vector2.One);
        if (!root.TryGetProperty("textures", out JsonElement textures) || textures.ValueKind != JsonValueKind.Array)
            return (null, null, null, Vector2.One);

        MaterialSource? Find(string role)
        {
            foreach (JsonElement texture in textures.EnumerateArray())
            {
                if (texture.ValueKind != JsonValueKind.Object ||
                    !texture.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String ||
                    name.GetString() != role ||
                    !texture.TryGetProperty("image", out JsonElement image) || image.ValueKind != JsonValueKind.String)
                    continue;
                return ReadPreviewTexture(texture, materialName, imageRoot, role);
            }
            return null;
        }

        Vector2 detailScale = Vector2.One;
        if (root.TryGetProperty("constants", out JsonElement constants) && constants.ValueKind == JsonValueKind.Array)
            foreach (JsonElement constant in constants.EnumerateArray())
                if (constant.ValueKind == JsonValueKind.Object &&
                    constant.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String &&
                    name.GetString() == "detailScale" &&
                    constant.TryGetProperty("literal", out JsonElement literal) && literal.ValueKind == JsonValueKind.Array &&
                    literal.GetArrayLength() == 4 &&
                    float.IsFinite(literal[0].GetSingle()) && float.IsFinite(literal[1].GetSingle()))
                    detailScale = new Vector2(literal[0].GetSingle(), literal[1].GetSingle());
        return (Find("normalMap"), Find("specularMap"), Find("detailMap"), detailScale);
    }

    private static MaterialSource? ReadPreviewTexture(JsonElement texture, string materialName, string imageRoot, string role)
    {
        if (!texture.TryGetProperty("image", out JsonElement image) || image.ValueKind != JsonValueKind.String ||
            image.GetString() is not { } imageName || string.IsNullOrWhiteSpace(imageName)) return null;
        string candidate = imageName.Replace('*', '_').Replace('\\', '/');
        if (Path.IsPathRooted(candidate) || candidate.Split('/').Any(part => part is "" or "." or ".."))
            return null;
        string full = Path.Combine(imageRoot, candidate);
        bool hasSource = File.Exists(full + ".image.json");
        string? imagePath = ImageExtensions.Select(extension => full + extension).FirstOrDefault(File.Exists);
        if (imagePath is null && !hasSource) return null;
        MaterialSamplerState state = ImagePreviewSampler;
        if (texture.TryGetProperty("samplerState", out JsonElement sampler) &&
            sampler.ValueKind == JsonValueKind.Object)
        {
            string? filter = sampler.TryGetProperty("filter", out JsonElement filterValue) &&
                filterValue.ValueKind == JsonValueKind.String ? filterValue.GetString() : null;
            string? mipMap = sampler.TryGetProperty("mipMap", out JsonElement mipValue) &&
                mipValue.ValueKind == JsonValueKind.String ? mipValue.GetString() : null;
            state = filter switch
            {
                "nearest" => MaterialSamplerState.FilterNearest,
                "linear" => MaterialSamplerState.FilterLinear,
                "aniso2x" => MaterialSamplerState.FilterAnisotropic2X,
                "aniso4x" => MaterialSamplerState.FilterAnisotropic4X,
                _ => MaterialSamplerState.FilterDisabled
            };
            state |= mipMap switch
            {
                "nearest" => MaterialSamplerState.MipMapNearest,
                "linear" => MaterialSamplerState.MipMapLinear,
                _ => MaterialSamplerState.MipMapDisabled
            };
            if (sampler.TryGetProperty("clampU", out JsonElement clampU) && clampU.ValueKind == JsonValueKind.True)
                state |= MaterialSamplerState.ClampU;
            if (sampler.TryGetProperty("clampV", out JsonElement clampV) && clampV.ValueKind == JsonValueKind.True)
                state |= MaterialSamplerState.ClampV;
            if (sampler.TryGetProperty("clampW", out JsonElement clampW) && clampW.ValueKind == JsonValueKind.True)
                state |= MaterialSamplerState.ClampW;
        }
        return new MaterialSource(materialName + "\0" + role, imagePath ?? "", false, state)
        {
            SourceImage = hasSource ? (Path.GetDirectoryName(imageRoot) ?? imageRoot, imageName) : null
        };
    }

    private static (string? Image, bool IsSky, MaterialWater? Water, Vector4 WaterColor, Vector4 EnvMapParms, Vector3 ColorTint, MaterialSamplerState SamplerState,
        MaterialSurfaceState Surface, MaterialGameFlags GameFlags, MaterialSurfaceTypeBits SurfaceTypeBits,
        string TechniqueSet) ReadMaterial(string path, string materialName, string imageRoot,
        out MaterialSource? waterFallback,
        out (MaterialSource? Normal, MaterialSource? Specular, MaterialSource? Detail, Vector2 DetailScale) previewMaps)
    {
        waterFallback = null;
        previewMaps = default;
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Invalid("Expected a material JSON object");
            RequireString("_game", "iw4");
            RequireString("_platform", "ps3");
            RequireString("_type", "material");
            MaterialSurfaceState surface = MaterialSurfaceState.Read(root);
            string techniqueSet = root.GetProperty("techniqueSet").GetString() ?? throw Invalid("Expected a techniqueSet name");
            if (root.TryGetProperty("_version", out var version) &&
                (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number is not (1 or 2)))
                throw Invalid("Expected material version 1 or 2");
            MaterialSurfaceTypeBits surfaceTypeBits = root.TryGetProperty("surfaceTypeBits", out var surfaceTypes)
                ? (MaterialSurfaceTypeBits)surfaceTypes.GetUInt32() : MaterialSurfaceTypeBits.None;
            MaterialGameFlags gameFlags = MaterialGameFlags.None;
            if (root.TryGetProperty("gameFlags", out var flags))
            {
                if (flags.ValueKind != JsonValueKind.Array)
                    throw Invalid("Expected a gameFlags array");
                foreach (var flag in flags.EnumerateArray())
                {
                    if (flag.ValueKind != JsonValueKind.String || !byte.TryParse(flag.GetString(),
                            NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
                        throw Invalid("Expected hexadecimal gameFlags strings");
                    gameFlags |= (MaterialGameFlags)value;
                }
            }
            bool hasSkyFlag = (gameFlags & MaterialGameFlags.Sky) != 0;
            previewMaps = ReadPreviewMaps(root, materialName, imageRoot, techniqueSet);
            if (!root.TryGetProperty("textures", out var textures))
            {
                if (hasSkyFlag) throw Invalid("A sky requires a color-map texture");
                if (techniqueSet is "w_water" or "wc_water")
                    throw Invalid("A native water technique requires a waterMap texture");
                Vector4 tint = ReadConstant("colorTint", Vector4.One);
                Vector3 untexturedTint = new(tint.X, tint.Y, tint.Z);
                return (null, false, null, Vector4.Zero, Vector4.Zero, untexturedTint, MaterialSamplerState.None,
                    surface, gameFlags, surfaceTypeBits, techniqueSet);
            }
            if (textures.ValueKind != JsonValueKind.Array)
                throw Invalid("Expected a textures array");
            JsonElement? colorMap = null;
            JsonElement? waterMap = null;
            bool isSky = false;
            foreach (var texture in textures.EnumerateArray())
            {
                if (texture.ValueKind != JsonValueKind.Object)
                    throw Invalid("Expected a texture object");
                // Sun sprites also carry Sky, but use the 2D texture semantic.
                // World-surface skies carry a ColorMap-semantic image.
                string? semanticName = texture.TryGetProperty("semantic", out var semantic) &&
                    semantic.ValueKind == JsonValueKind.String ? semantic.GetString() : null;
                if (semanticName == "waterMap")
                {
                    if (waterMap is not null) throw Invalid("A native water material requires exactly one waterMap texture");
                    waterMap = texture;
                }
                if (hasSkyFlag && semanticName == "colorMap")
                {
                    if (isSky) throw Invalid("A sky requires exactly one color-map texture");
                    colorMap = texture;
                    isSky = true;
                }
                else if (colorMap is null && texture.TryGetProperty("name", out var name) &&
                         name.ValueKind == JsonValueKind.String && name.GetString() == "colorMap")
                    colorMap = texture;
            }
            MaterialWater? water = null;
            Vector4 waterColor = Vector4.Zero;
            if (waterMap is { } nativeWaterMap)
            {
                if (techniqueSet is not ("w_water" or "wc_water"))
                    throw new NotSupportedException($"Material '{path}': the supported native water profile requires the w_water or wc_water technique set.");
                if (surfaceTypeBits != MaterialSurfaceTypeBits.Water ||
                    gameFlags != (MaterialGameFlags.NoMarks | MaterialGameFlags.HasReflection))
                    throw new NotSupportedException($"Material '{path}': the supported native water profile requires the proven Water surface type and 0x14 game flags.");
                water = ReadWaterMap(nativeWaterMap);
                if (colorMap is { } fallback)
                    waterFallback = ReadPreviewTexture(fallback, materialName, imageRoot, "colorMap");
                waterColor = ReadConstant("waterColor", Vector4.Zero, required: true);
            }
            else if (techniqueSet is "w_water" or "wc_water")
                throw Invalid("A native water technique requires a waterMap texture");
            Vector4 envMapParms = ReadConstant("envMapParms", Vector4.Zero, required: water is not null);
            Vector4 tintLiteral = ReadConstant("colorTint", Vector4.One);
            Vector3 colorTint = new(tintLiteral.X, tintLiteral.Y, tintLiteral.Z);
            if ((waterMap ?? colorMap) is not { } selected)
                return (null, false, water, waterColor, envMapParms, colorTint, MaterialSamplerState.None,
                    surface, gameFlags, surfaceTypeBits, techniqueSet);
            bool hasSampler = selected.TryGetProperty("samplerState", out var sampler);
            if (!hasSampler || sampler.ValueKind != JsonValueKind.Object)
                throw Invalid("Expected a colorMap samplerState object");
            MaterialSamplerState samplerState = ReadSamplerValue("filter") switch
            {
                "disabled" => MaterialSamplerState.FilterDisabled,
                "nearest" => MaterialSamplerState.FilterNearest,
                "linear" => MaterialSamplerState.FilterLinear,
                "aniso2x" => MaterialSamplerState.FilterAnisotropic2X,
                "aniso4x" => MaterialSamplerState.FilterAnisotropic4X,
                _ => throw Invalid("Unsupported colorMap filter")
            };
            samplerState |= ReadSamplerValue("mipMap") switch
            {
                "disabled" => MaterialSamplerState.MipMapDisabled,
                "nearest" => MaterialSamplerState.MipMapNearest,
                "linear" => MaterialSamplerState.MipMapLinear,
                _ => throw Invalid("Unsupported colorMap mipMap")
            };
            if (ReadClamp("clampU")) samplerState |= MaterialSamplerState.ClampU;
            if (ReadClamp("clampV")) samplerState |= MaterialSamplerState.ClampV;
            if (ReadClamp("clampW")) samplerState |= MaterialSamplerState.ClampW;
            if (!selected.TryGetProperty("image", out var image) || image.ValueKind == JsonValueKind.Null)
                return (null, isSky, water, waterColor, envMapParms, colorTint, samplerState,
                    surface, gameFlags, surfaceTypeBits, techniqueSet);
            if (image.ValueKind != JsonValueKind.String)
                throw Invalid("Expected a colorMap image name");
            string? imageName = image.GetString();
            return (string.IsNullOrWhiteSpace(imageName) ? null : imageName, isSky, water, waterColor, envMapParms,
                colorTint, samplerState, surface, gameFlags, surfaceTypeBits, techniqueSet);

            Vector4 ReadConstant(string key, Vector4 fallback, bool required = false)
            {
                bool hasConstants = root.TryGetProperty("constants", out var constants);
                if (!hasConstants || constants.ValueKind != JsonValueKind.Array)
                {
                    if (required) throw Invalid($"A native water material requires a {key} constant");
                    if (hasConstants) throw Invalid("Expected a constants array");
                    return fallback;
                }
                JsonElement? match = null;
                foreach (JsonElement constant in constants.EnumerateArray())
                    if (constant.ValueKind == JsonValueKind.Object && constant.TryGetProperty("name", out var constantName) &&
                        constantName.ValueKind == JsonValueKind.String && constantName.GetString() == key)
                    {
                        if (match is not null) throw Invalid(required
                            ? $"A native water material requires exactly one {key} constant"
                            : $"Expected exactly one {key} constant");
                        match = constant;
                    }
                if (match is not { } selectedConstant)
                {
                    if (required) throw Invalid($"A native water material requires a four-component {key} constant");
                    return fallback;
                }
                if (!selectedConstant.TryGetProperty("literal", out var literal) ||
                    literal.ValueKind != JsonValueKind.Array || literal.GetArrayLength() != 4)
                    throw Invalid(required ? $"A native water material requires a four-component {key} constant"
                        : $"Expected a four-component {key} constant");
                var value = new Vector4(literal[0].GetSingle(), literal[1].GetSingle(),
                    literal[2].GetSingle(), literal[3].GetSingle());
                if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) ||
                    !float.IsFinite(value.W))
                    throw Invalid(required ? $"A native water material has a non-finite {key} constant"
                        : $"Expected a finite {key} constant");
                return value;
            }

            MaterialWater ReadWaterMap(JsonElement texture)
            {
                if (!texture.TryGetProperty("image", out var waterImage) || waterImage.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(waterImage.GetString()))
                    throw Invalid("A native waterMap requires its simulation image name");
                if (!texture.TryGetProperty("water", out var parameters) || parameters.ValueKind != JsonValueKind.Object)
                    throw Invalid("A native waterMap requires simulation parameters");
                if (!parameters.TryGetProperty("h0", out var h0) || h0.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(h0.GetString()) ||
                    !parameters.TryGetProperty("wTerm", out var wTerm) || wTerm.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(wTerm.GetString()))
                    throw Invalid("A native waterMap requires its exported H0 and WTerm spectra");
                int m = parameters.GetProperty("m").GetInt32(), n = parameters.GetProperty("n").GetInt32();
                float lx = parameters.GetProperty("lx").GetSingle(), lz = parameters.GetProperty("lz").GetSingle();
                float gravity = parameters.GetProperty("gravity").GetSingle();
                float windVelocity = parameters.GetProperty("windvel").GetSingle();
                float amplitude = parameters.GetProperty("amplitude").GetSingle();
                float floatTime = parameters.GetProperty("floatTime").GetSingle();
                JsonElement codeConstant = parameters.GetProperty("codeConstant");
                JsonElement wind = parameters.GetProperty("winddir");
                if (m <= 0 || n <= 0 || !float.IsFinite(lx) || lx <= 0 || !float.IsFinite(lz) || lz <= 0 ||
                    !float.IsFinite(gravity) || gravity <= 0 || !float.IsFinite(windVelocity) || windVelocity < 0 ||
                    !float.IsFinite(amplitude) || amplitude < 0 || !float.IsFinite(floatTime) ||
                    codeConstant.ValueKind != JsonValueKind.Array || codeConstant.GetArrayLength() != 4 ||
                    Enumerable.Range(0, 4).Any(index => !float.IsFinite(codeConstant[index].GetSingle())) ||
                    wind.ValueKind != JsonValueKind.Array ||
                    wind.GetArrayLength() != 2 || !float.IsFinite(wind[0].GetSingle()) ||
                    !float.IsFinite(wind[1].GetSingle()))
                    throw Invalid("A native waterMap has invalid simulation parameters");
                int count = checked(m * n);
                float[] h0Values = ReadSpectrum(h0.GetString() ?? throw Invalid("Missing H0 spectrum"), checked(count * 2));
                float[] frequencies = ReadSpectrum(wTerm.GetString() ?? throw Invalid("Missing WTerm spectrum"), count);
                var real = new float[count];
                var imaginary = new float[count];
                for (int index = 0; index < count; index++)
                {
                    real[index] = h0Values[index * 2];
                    imaginary[index] = h0Values[index * 2 + 1];
                }
                return new MaterialWater
                {
                    M = m, N = n, Lx = lx, Lz = lz, Gravity = gravity,
                    WindVelocity = windVelocity, WindDirection = new MaterialVec2(wind[0].GetSingle(), wind[1].GetSingle()),
                    Amplitude = amplitude, Writable = new MaterialWaterWritable(unchecked((uint)BitConverter.SingleToInt32Bits(floatTime))),
                    CodeConstant = new MaterialVec4(codeConstant[0].GetSingle(), codeConstant[1].GetSingle(),
                        codeConstant[2].GetSingle(), codeConstant[3].GetSingle()),
                    H0X = real, H0Y = imaginary, WTerm = frequencies
                };

                float[] ReadSpectrum(string encoded, int length)
                {
                    byte[] bytes = Convert.FromBase64String(encoded);
                    if (bytes.Length != checked(length * sizeof(float)))
                        throw Invalid("A native waterMap spectrum does not match its dimensions");
                    var values = new float[length];
                    for (int index = 0; index < length; index++)
                    {
                        values[index] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * sizeof(float), sizeof(float)));
                        if (!float.IsFinite(values[index]))
                            throw Invalid("A native waterMap spectrum contains a non-finite value");
                    }
                    return values;
                }
            }

            string ReadSamplerValue(string property)
            {
                if (!sampler.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
                    throw Invalid($"Expected a colorMap samplerState {property} string");
                return value.GetString() ?? "";
            }

            bool ReadClamp(string property)
            {
                if (!sampler.TryGetProperty(property, out var value) ||
                    value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw Invalid($"Expected a colorMap samplerState {property} boolean");
                return value.GetBoolean();
            }

            void RequireString(string property, string expected)
            {
                if (root.TryGetProperty(property, out var value) &&
                    (value.ValueKind != JsonValueKind.String || value.GetString() != expected))
                    throw Invalid($"Expected {property} '{expected}'");
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Material '{path}' contains invalid JSON: {exception.Message}", exception);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"Material '{path}' has missing or invalid native fields: {exception.Message}", exception);
        }

        InvalidDataException Invalid(string reason) => new($"Material '{path}': {reason}.");
    }
}
