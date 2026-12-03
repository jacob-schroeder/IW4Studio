using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Formats.XModel;

/// <summary>Compiles imported GLB material facts against a compatible native IW4 material template.</summary>
public static class XModelImportedMaterialCompiler
{
    public static string ImportedMaterialName(
        string? modelName,
        XModelExportMaterial source,
        MaterialAsset template)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(template);
        XModelImportMaterial imported = source.ImportMaterial ??
            throw new ArgumentException("The source has no GLB material facts.", nameof(source));
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(hash, modelName);
        AppendString(hash, source.Name);
        AppendString(hash, template.Info.Name);
        foreach (float value in new[]
                 {
                     imported.BaseColorFactor.X,
                     imported.BaseColorFactor.Y,
                     imported.BaseColorFactor.Z,
                     imported.BaseColorFactor.W
                 })
        {
            AppendSingle(hash, value);
        }
        AppendByte(hash, (byte)imported.AlphaMode);
        AppendSingle(hash, imported.AlphaCutoff);
        AppendByte(hash, imported.BaseColorImage is null ? (byte)0 : (byte)1);
        if (imported.BaseColorImage is { } image)
            AppendImage(hash, image);
        AppendByte(hash, imported.NormalImage is null ? (byte)0 : (byte)1);
        if (imported.NormalImage is { } normalImage)
            AppendImage(hash, normalImage);
        AppendSingle(hash, imported.NormalScale);
        AppendByte(hash, imported.DoubleSided ? (byte)1 : (byte)0);
        if (imported.HasMetallicRoughness)
        {
            AppendByte(hash, 1);
            AppendByte(hash, imported.MetallicFactor.HasValue ? (byte)1 : (byte)0);
            if (imported.MetallicFactor is float metallic)
                AppendSingle(hash, metallic);
            AppendByte(hash, imported.RoughnessFactor.HasValue ? (byte)1 : (byte)0);
            if (imported.RoughnessFactor is float roughness)
                AppendSingle(hash, roughness);
            AppendByte(hash, imported.MetallicRoughnessImage is null ? (byte)0 : (byte)1);
            if (imported.MetallicRoughnessImage is { } packedImage)
                AppendImage(hash, packedImage);
        }
        byte colorReadFlag = ColorReadFlag(template);
        if (colorReadFlag != 1)
            AppendByte(hash, colorReadFlag);
        string digest = Convert.ToHexString(hash.GetHashAndReset())
            .ToLowerInvariant()[..16];
        string model = SafeNamePart(modelName, "xmodel", 40);
        string material = SafeNamePart(source.Name, "material", 40);
        return $"{model}_studio_{material}_{digest}";
    }

    // The stock character shader squares its sampled albedo. Its color image
    // therefore supplies encoded RGB with hardware sRGB decoding disabled.
    private static byte ColorReadFlag(MaterialAsset template) =>
        template.Textures.FirstOrDefault(row => row.Semantic == TextureSemantic.ColorMap)?.Image?.UseSrgbReads ?? 1;

    public static bool IsCompatibleImportTemplate(
        XModelExportMaterial source,
        MaterialAsset template,
        out string? blocker,
        bool standalone = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(template);
        blocker = null;
        if (source.ImportMaterial is not { } imported)
        {
            blocker = "The source has no GLB material facts.";
            return false;
        }
        if (template.Textures.Count(row => row.Semantic == TextureSemantic.ColorMap) != 1)
        {
            blocker = "The IW4 template must have exactly one ColorMap texture row.";
            return false;
        }
        if (template.Textures.Any(row => row.Semantic == TextureSemantic.WaterMap))
        {
            blocker = "Water-material templates cannot be used for imported XModel materials.";
            return false;
        }
        int normalRows = template.Textures.Count(row => row.Semantic == TextureSemantic.NormalMap);
        if (imported.NormalImage is not null && normalRows != 1)
        {
            blocker = "A GLB normal map requires exactly one IW4 NormalMap texture row.";
            return false;
        }
        if (imported.NormalImage is not null && template.Textures.Any(row =>
                row.Semantic is not (TextureSemantic.ColorMap or TextureSemantic.NormalMap) &&
                !(standalone && row.Semantic == TextureSemantic.SpecularMap)))
        {
            blocker = "The IW4 template contains texture rows that cannot be mapped with this GLB normal map.";
            return false;
        }
        if (!TryResolveTemplateAlphaMode(
                template,
                out XModelImportAlphaMode templateAlpha,
                out float? templateAlphaCutoff))
        {
            blocker = "The IW4 template has no single proven camera-color alpha behavior.";
            return false;
        }
        if (templateAlpha != imported.AlphaMode)
        {
            blocker = $"GLB alpha mode {imported.AlphaMode.ToString().ToUpperInvariant()} is incompatible with the template's {templateAlpha.ToString().ToUpperInvariant()} state.";
            return false;
        }
        if (imported.AlphaMode == XModelImportAlphaMode.Mask &&
            (templateAlphaCutoff is not float cutoff ||
             MathF.Abs(cutoff - imported.AlphaCutoff) > 0.000001f))
        {
            blocker = $"GLB alpha cutoff {imported.AlphaCutoff:G9} is incompatible with the template's proven alpha-test threshold.";
            return false;
        }
        return true;
    }

    public static bool TryCompile(
        string? modelName,
        XModelExportMaterial source,
        MaterialAsset template,
        out MaterialAsset? material,
        out GfxImageAsset? colorImage,
        out GfxImageAsset? normalImage,
        out GfxImageAsset? specularImage,
        out string? blocker,
        bool standalone = false)
    {
        material = null;
        colorImage = null;
        normalImage = null;
        specularImage = null;
        blocker = null;
        XModelImportMaterial imported = source.ImportMaterial!;
        if (!IsCompatibleImportTemplate(source, template, out blocker, standalone))
            return false;
        MaterialTextureDef colorRow = template.Textures.Single(row =>
            row.Semantic == TextureSemantic.ColorMap);
        MaterialTextureDef? normalRow = standalone || imported.NormalImage is not null
            ? template.Textures.SingleOrDefault(row => row.Semantic == TextureSemantic.NormalMap) : null;
        MaterialTextureDef? specularRow = standalone
            ? template.Textures.SingleOrDefault(row => row.Semantic == TextureSemantic.SpecularMap) : null;

        try
        {
            string materialName = ImportedMaterialName(modelName, source, template);
            colorImage = CreateColorImage(materialName + "_color", imported,
                useSrgbReads: ColorReadFlag(template), contentAddressed: standalone);
            if (normalRow is not null)
            {
                XModelImportImage normalSource = imported.NormalImage ?? FlatNormalImage();
                normalImage = CreateNormalImage(materialName + "_normal", normalSource, imported.NormalScale, standalone);
            }
            if (specularRow is not null)
                specularImage = imported.HasMetallicRoughness
                    ? CreateSpecularImage(imported)
                    : CreateNeutralSpecularImage();
            material = CloneMaterialTemplate(
                template,
                materialName,
                colorRow,
                colorImage,
                normalRow,
                normalImage,
                imported.DoubleSided,
                specularRow: specularRow,
                specularImage: specularImage);
            return true;
        }
        catch (Exception exception) when (exception is
            InvalidDataException or OverflowException or ArgumentException)
        {
            blocker = exception.Message;
            material = null;
            colorImage = null;
            normalImage = null;
            specularImage = null;
            return false;
        }
    }

    internal static bool TryResolveTemplateAlphaMode(
        MaterialAsset template,
        out XModelImportAlphaMode alphaMode,
        out float? alphaCutoff)
    {
        alphaMode = default;
        alphaCutoff = null;
        if (template.StateBitsEntries.Count != MaterialAsset.TechniqueSlotCount ||
            template.TechniqueSet?.TechniqueSlots.Count != MaterialAsset.TechniqueSlotCount)
        {
            return false;
        }
        var modes = new HashSet<XModelImportAlphaMode>();
        var alphaCutoffs = new HashSet<float>();
        MaterialTechniqueSlot[] populated = template.TechniqueSet.TechniqueSlots
            .Where(slot => slot.Technique is not null)
            .OrderBy(slot => slot.Index)
            .ToArray();
        MaterialTechniqueSlot? selected = populated.FirstOrDefault(slot =>
                slot.Index == (int)MaterialTechniqueType.Lit) ??
            populated.FirstOrDefault(slot =>
                slot.Index == (int)MaterialTechniqueType.Emissive) ??
            populated.FirstOrDefault();
        if (selected?.Technique is not { } technique ||
            (uint)selected.Index >= MaterialAsset.TechniqueSlotCount ||
            technique.Passes.Count == 0 ||
            technique.PassCount != technique.Passes.Count)
        {
            return false;
        }
        int firstState = template.StateBitsEntries[selected.Index].StateBitsIndex;
        for (int pass = 0; pass < technique.Passes.Count; pass++)
        {
            int stateIndex = firstState + pass;
            if ((uint)stateIndex >= (uint)template.StateBits.Count ||
                template.StateBits[stateIndex].LoadBits.Count != 2)
            {
                return false;
            }
            uint word = template.StateBits[stateIndex].LoadBits[0];
            bool blend = (word & GfxStateBitsEncoding.BlendOperationRgbMask) != 0;
            bool alphaTest = (word & (uint)GfxStateBits0Flags.AlphaTestDisabled) == 0;
            if (!blend && alphaTest)
            {
                var test = (GfxAlphaTest)((word & GfxStateBitsEncoding.AlphaTestMask) >>
                    GfxStateBitsEncoding.AlphaTestShift);
                if (test == GfxAlphaTest.GreaterThanZero)
                    alphaCutoffs.Add(0f);
                else if (test == GfxAlphaTest.GreaterThanOrEqualTo128)
                    alphaCutoffs.Add(0.5f);
                else
                    return false;
            }
            modes.Add(blend
                ? XModelImportAlphaMode.Blend
                : alphaTest
                    ? XModelImportAlphaMode.Mask
                    : XModelImportAlphaMode.Opaque);
        }
        if (modes.Count != 1)
            return false;
        alphaMode = modes.Single();
        if (alphaMode == XModelImportAlphaMode.Mask)
        {
            if (alphaCutoffs.Count != 1)
                return false;
            alphaCutoff = alphaCutoffs.Single();
        }
        return true;
    }

    internal static MaterialAsset CloneMaterialTemplate(
        MaterialAsset template,
        string name,
        MaterialTextureDef colorRow,
        GfxImageAsset colorImage,
        MaterialTextureDef? normalRow,
        GfxImageAsset? normalImage,
        bool doubleSided,
        MaterialTechniqueSetAsset? techniqueSet = null,
        IReadOnlyList<MaterialConstantDef>? constants = null,
        MaterialTextureDef? specularRow = null,
        GfxImageAsset? specularImage = null)
    {
        MaterialConstantDef[] copiedConstants = (constants ?? template.Constants)
            .Select(row => new MaterialConstantDef
            {
                NameHash = row.NameHash,
                NameBytes = row.NameBytes.ToArray(),
                Literal = row.Literal
            }).ToArray();
        return new MaterialAsset
        {
            Info = new MaterialInfo
            {
                Name = name,
                GameFlags = template.Info.GameFlags,
                SortKey = template.Info.SortKey,
                TextureAtlasRowCount = template.Info.TextureAtlasRowCount,
                TextureAtlasColumnCount = template.Info.TextureAtlasColumnCount,
                DrawSurf = template.Info.DrawSurf,
                SurfaceTypeBits = template.Info.SurfaceTypeBits,
                HashIndex = template.Info.HashIndex,
                Pad16 = template.Info.Pad16
            },
            StateBitsEntries = template.StateBitsEntries.ToArray(),
            TextureCount = template.TextureCount,
            ConstantCount = checked((byte)copiedConstants.Length),
            StateBitsCount = template.StateBitsCount,
            StateFlags = doubleSided
                ? template.StateFlags & ~(
                    MaterialStateFlags.CullBack |
                    MaterialStateFlags.CullFront |
                    MaterialStateFlags.CullBackShadow |
                    MaterialStateFlags.CullFrontShadow)
                : template.StateFlags,
            CameraRegion = template.CameraRegion,
            LayerCount = template.LayerCount,
            Pad43 = template.Pad43,
            InlineTechniqueSlotStateBits = template.InlineTechniqueSlotStateBits.ToArray(),
            Pad8E = template.Pad8E,
            RuntimeTechniqueSlotStateBits = template.RuntimeTechniqueSlotStateBits.ToArray(),
            TechniqueSet = techniqueSet ?? template.TechniqueSet,
            Textures = template.Textures.Select(row => new MaterialTextureDef
            {
                NameHash = row.NameHash,
                NameStart = row.NameStart,
                NameEnd = row.NameEnd,
                SamplerState = row.SamplerState,
                Semantic = row.Semantic,
                Data = ReferenceEquals(row, colorRow)
                    ? colorImage
                    : ReferenceEquals(row, normalRow)
                        ? normalImage
                        : ReferenceEquals(row, specularRow)
                            ? specularImage
                        : row.Data
            }).ToArray(),
            Constants = copiedConstants,
            StateBits = template.StateBits.Select(row =>
                CloneStateBits(row, doubleSided)).ToArray(),
            SubMaterialNames = template.SubMaterialNames.Select(row => new MaterialLayerName(
                row.Index,
                default,
                row.Value)).ToArray()
        };
    }

    private static GfxStateBits CloneStateBits(
        GfxStateBits source,
        bool doubleSided)
    {
        uint[] loadBits = source.LoadBits.ToArray();
        if (doubleSided && loadBits.Length > 0)
        {
            loadBits[0] =
                (loadBits[0] & ~GfxStateBitsEncoding.CullFaceMask) |
                ((uint)GfxCullFace.None << GfxStateBitsEncoding.CullFaceShift);
        }
        return new GfxStateBits
        {
            LoadBits = loadBits,
            CommandWordCount = source.CommandWordCount
        };
    }

    internal static GfxImageAsset CreateColorImage(
        string name,
        XModelImportMaterial material,
        byte useSrgbReads,
        bool useWeaponCamoStorage = false,
        bool contentAddressed = false)
    {
        XModelImportImage? source = material.BaseColorImage;
        bool splitMetallic = contentAddressed && !useWeaponCamoStorage && material.HasMetallicRoughness;
        XModelImportImage? packed = splitMetallic ? material.MetallicRoughnessImage : null;
        float metallicFactor = material.MetallicFactor ?? 1f;
        if (splitMetallic && (!float.IsFinite(metallicFactor) || metallicFactor is < 0f or > 1f))
            throw new InvalidDataException("Imported metallic factor must be within [0, 1].");
        ValidateImage(source, "base-color");
        ValidateImage(packed, "metallic/roughness");
        int width = Math.Max(source?.Width ?? 4, splitMetallic && metallicFactor > 0f ? packed?.Width ?? 0 : 0);
        int height = Math.Max(source?.Height ?? 4, splitMetallic && metallicFactor > 0f ? packed?.Height ?? 0 : 0);
        if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
            throw new InvalidDataException("Imported base-color image dimensions exceed IW4 limits.");
        int pixelBytes = checked(width * height * 4);
        int payloadBytes = checked((pixelBytes + 0x7f) & ~0x7f);
        var payload = new byte[payloadBytes];
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int sourceOffset = pixel * 4;
            int x = pixel % width;
            int y = pixel / width;
            float diffuseFraction = splitMetallic
                ? 1f - metallicFactor * Sample(packed, 2, x, y, width, height, srgb: false)
                : 1f;
            float alpha = material.AlphaMode == XModelImportAlphaMode.Opaque
                ? 1f
                : Sample(source, 3, x, y, width, height, srgb: false) * material.BaseColorFactor.W;
            int destination = sourceOffset;
            payload[destination] = ToByte(alpha);
            if (useWeaponCamoStorage)
            {
                payload[destination + 1] = source is null ? byte.MaxValue : source.RgbaBytes[sourceOffset];
                payload[destination + 2] = source is null ? byte.MaxValue : source.RgbaBytes[sourceOffset + 1];
                payload[destination + 3] = source is null ? byte.MaxValue : source.RgbaBytes[sourceOffset + 2];
            }
            else
            {
                payload[destination + 1] = ToByte(LinearToSrgb(
                    Sample(source, 0, x, y, width, height, srgb: true) * material.BaseColorFactor.X * diffuseFraction));
                payload[destination + 2] = ToByte(LinearToSrgb(
                    Sample(source, 1, x, y, width, height, srgb: true) * material.BaseColorFactor.Y * diffuseFraction));
                payload[destination + 3] = ToByte(LinearToSrgb(
                    Sample(source, 2, x, y, width, height, srgb: true) * material.BaseColorFactor.Z * diffuseFraction));
            }
        }
        if (contentAddressed)
            CompactUniformPixels(ref width, ref height, ref payload);
        return new GfxImageAsset
        {
            Format = (byte)((byte)GfxImageBaseFormat.A8R8G8B8 | (byte)GfxImageFormatFlags.Linear),
            LevelCount = 1,
            DimensionCount = GfxImageDimension.TwoDimensional,
            TextureControl1 = 0x0001aae4,
            Width = checked((ushort)width),
            Height = checked((ushort)height),
            Depth = 1,
            MemoryLocation = GfxImageMemoryLocation.Local,
            RenderTargetPitch = checked((uint)width * 4u),
            MapType = MapType.TwoDimensional,
            TextureSemantic = TextureSemantic.ColorMap,
            Category = ImageCategory.LoadFromFile,
            UseSrgbReads = useSrgbReads,
            CardMemory = checked((uint)payload.Length),
            BaseWidth = checked((ushort)width),
            BaseHeight = checked((ushort)height),
            BaseDepth = 1,
            BaseLevelCount = 1,
            // Inline fastfile pixels are zone-owned, as in ImageSourceCompiler.
            Cached = GfxImageCached.No,
            PayloadByteCount = payload.Length,
            PayloadBytes = payload,
            Name = contentAddressed
                ? GeneratedImageName(TextureSemantic.ColorMap, (ushort)width, (ushort)height, useSrgbReads, payload)
                : name
        };
    }

    private static GfxImageAsset CreateNormalImage(
        string name,
        XModelImportImage source,
        float normalScale,
        bool contentAddressed)
    {
        int width = source.Width;
        int height = source.Height;
        if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
            throw new InvalidDataException("Imported normal image dimensions exceed IW4 limits.");
        int pixelBytes = checked(width * height * 4);
        if (source.RgbaBytes.Count != pixelBytes)
            throw new InvalidDataException("Imported normal image pixels do not match its dimensions.");
        int payloadBytes = checked((pixelBytes + 0x7f) & ~0x7f);
        var payload = new byte[payloadBytes];
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int offset = pixel * 4;
            var normal = new Vector3(
                (source.RgbaBytes[offset] / 255f * 2f - 1f) * normalScale,
                (source.RgbaBytes[offset + 1] / 255f * 2f - 1f) * normalScale,
                source.RgbaBytes[offset + 2] / 255f * 2f - 1f);
            normal = normal.LengthSquared() > 0.00000001f &&
                float.IsFinite(normal.LengthSquared())
                    ? Vector3.Normalize(normal)
                    : Vector3.UnitZ;
            byte x = ToByte(normal.X * 0.5f + 0.5f);
            payload[offset] = x;
            payload[offset + 1] = x;
            payload[offset + 2] = ToByte(normal.Y * 0.5f + 0.5f);
            payload[offset + 3] = ToByte(normal.Z * 0.5f + 0.5f);
        }
        if (contentAddressed)
            CompactUniformPixels(ref width, ref height, ref payload);
        return new GfxImageAsset
        {
            Format = (byte)((byte)GfxImageBaseFormat.A8R8G8B8 | (byte)GfxImageFormatFlags.Linear),
            LevelCount = 1,
            DimensionCount = GfxImageDimension.TwoDimensional,
            TextureControl1 = 0x0001aae4,
            Width = checked((ushort)width),
            Height = checked((ushort)height),
            Depth = 1,
            MemoryLocation = GfxImageMemoryLocation.Local,
            RenderTargetPitch = checked((uint)width * 4u),
            MapType = MapType.TwoDimensional,
            TextureSemantic = TextureSemantic.NormalMap,
            Category = ImageCategory.LoadFromFile,
            UseSrgbReads = 0,
            CardMemory = checked((uint)payload.Length),
            BaseWidth = checked((ushort)width),
            BaseHeight = checked((ushort)height),
            BaseDepth = 1,
            BaseLevelCount = 1,
            Cached = GfxImageCached.No,
            PayloadByteCount = payload.Length,
            PayloadBytes = payload,
            Name = contentAddressed
                ? GeneratedImageName(TextureSemantic.NormalMap, (ushort)width, (ushort)height, 0, payload)
                : name
        };
    }

    private static XModelImportImage FlatNormalImage()
    {
        var pixels = new byte[4 * 4 * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 128;
            pixels[offset + 1] = 128;
            pixels[offset + 2] = 255;
            pixels[offset + 3] = 255;
        }
        return new XModelImportImage(4, 4, pixels);
    }

    private static GfxImageAsset CreateNeutralSpecularImage()
    {
        // The stock character shader samples this third texture. Black removes the
        // stock character's painted specular pattern from imported geometry.
        var payload = new byte[128];
        return CreateSpecularAsset(4, 4, payload);
    }

    private static GfxImageAsset CreateSpecularImage(XModelImportMaterial material)
    {
        float metallicFactor = material.MetallicFactor ?? 1f;
        float roughnessFactor = material.RoughnessFactor ?? 1f;
        if (!float.IsFinite(metallicFactor) || metallicFactor is < 0f or > 1f ||
            !float.IsFinite(roughnessFactor) || roughnessFactor is < 0f or > 1f)
            throw new InvalidDataException("Imported metallic and roughness factors must be within [0, 1].");

        XModelImportImage? packed = material.MetallicRoughnessImage;
        XModelImportImage? baseColor = metallicFactor > 0f ? material.BaseColorImage : null;
        ValidateImage(packed, "metallic/roughness");
        ValidateImage(baseColor, "base-color");
        int width = Math.Max(4, Math.Max(packed?.Width ?? 0, baseColor?.Width ?? 0));
        int height = Math.Max(4, Math.Max(packed?.Height ?? 0, baseColor?.Height ?? 0));
        int pixelBytes = checked(width * height * 4);
        var payload = new byte[checked((pixelBytes + 0x7f) & ~0x7f)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float metal = metallicFactor * Sample(packed, 2, x, y, width, height, srgb: false);
            float roughness = roughnessFactor * Sample(packed, 1, x, y, width, height, srgb: false);
            int offset = (y * width + x) * 4;
            // The army body's lp_fog_r0c0n0s0px_nc_sm3 samples specular at 0x080,
            // selects the probe mip with 6 - 8*alpha at 0x0A0, and multiplies
            // specular RGB twice at 0x250/0x2F0. Approximate glTF roughness
            // with inverse gloss and encode linear reflectance into that RGB domain.
            payload[offset] = ToByte(1f - roughness);
            for (int channel = 0; channel < 3; channel++)
            {
                float factor = channel switch
                {
                    0 => material.BaseColorFactor.X,
                    1 => material.BaseColorFactor.Y,
                    _ => material.BaseColorFactor.Z
                };
                float albedo = Sample(baseColor, channel, x, y, width, height, srgb: true) * factor;
                float f0 = 0.04f * (1f - metal) + albedo * metal;
                payload[offset + channel + 1] = ToByte(MathF.Sqrt(Math.Clamp(f0, 0f, 1f)));
            }
        }
        CompactUniformPixels(ref width, ref height, ref payload);
        return CreateSpecularAsset(width, height, payload);
    }

    private static GfxImageAsset CreateSpecularAsset(int width, int height, byte[] payload)
    {
        return new GfxImageAsset
        {
            Format = (byte)((byte)GfxImageBaseFormat.A8R8G8B8 | (byte)GfxImageFormatFlags.Linear),
            LevelCount = 1,
            DimensionCount = GfxImageDimension.TwoDimensional,
            TextureControl1 = 0x0001aae4,
            Width = checked((ushort)width),
            Height = checked((ushort)height),
            Depth = 1,
            MemoryLocation = GfxImageMemoryLocation.Local,
            RenderTargetPitch = checked((uint)width * 4u),
            MapType = MapType.TwoDimensional,
            TextureSemantic = TextureSemantic.SpecularMap,
            Category = ImageCategory.LoadFromFile,
            UseSrgbReads = 0,
            CardMemory = checked((uint)payload.Length),
            BaseWidth = checked((ushort)width),
            BaseHeight = checked((ushort)height),
            BaseDepth = 1,
            BaseLevelCount = 1,
            Cached = GfxImageCached.No,
            PayloadByteCount = payload.Length,
            PayloadBytes = payload,
            Name = GeneratedImageName(TextureSemantic.SpecularMap, (ushort)width, (ushort)height, 0, payload)
        };
    }

    private static void ValidateImage(XModelImportImage? image, string usage)
    {
        if (image is null)
            return;
        if (image.Width is <= 0 or > ushort.MaxValue || image.Height is <= 0 or > ushort.MaxValue ||
            image.RgbaBytes.Count != checked(image.Width * image.Height * 4))
            throw new InvalidDataException($"Imported {usage} image dimensions or pixels are invalid.");
    }

    private static float Sample(
        XModelImportImage? image, int channel, int x, int y, int width, int height, bool srgb)
    {
        if (image is null)
            return 1f;
        if (image.Width == width && image.Height == height)
            return SampleTexel(image, channel, x, y, srgb);
        float sampleX = (x + 0.5f) * image.Width / width - 0.5f;
        float sampleY = (y + 0.5f) * image.Height / height - 0.5f;
        int x0 = (int)MathF.Floor(sampleX);
        int y0 = (int)MathF.Floor(sampleY);
        float tx = sampleX - x0;
        float ty = sampleY - y0;
        float a = SampleTexel(image, channel, x0, y0, srgb);
        float b = SampleTexel(image, channel, x0 + 1, y0, srgb);
        float c = SampleTexel(image, channel, x0, y0 + 1, srgb);
        float d = SampleTexel(image, channel, x0 + 1, y0 + 1, srgb);
        return (a + (b - a) * tx) * (1f - ty) + (c + (d - c) * tx) * ty;
    }

    private static float SampleTexel(XModelImportImage image, int channel, int x, int y, bool srgb)
    {
        int wrappedX = (x % image.Width + image.Width) % image.Width;
        int wrappedY = (y % image.Height + image.Height) % image.Height;
        float value = image.RgbaBytes[(wrappedY * image.Width + wrappedX) * 4 + channel] / 255f;
        return srgb ? SrgbToLinear(value) : value;
    }

    private static void CompactUniformPixels(ref int width, ref int height, ref byte[] payload)
    {
        if (width == 4 && height == 4)
            return;
        for (int offset = 4; offset < width * height * 4; offset += 4)
        {
            if (payload[offset] != payload[0] || payload[offset + 1] != payload[1] ||
                payload[offset + 2] != payload[2] || payload[offset + 3] != payload[3])
                return;
        }
        var compact = new byte[128];
        for (int offset = 0; offset < 4 * 4 * 4; offset += 4)
            payload.AsSpan(0, 4).CopyTo(compact.AsSpan(offset, 4));
        width = 4;
        height = 4;
        payload = compact;
    }

    private static string GeneratedImageName(
        TextureSemantic semantic, ushort width, ushort height, byte useSrgbReads, byte[] payload)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendByte(hash, (byte)semantic);
        AppendByte(hash, (byte)((byte)GfxImageBaseFormat.A8R8G8B8 | (byte)GfxImageFormatFlags.Linear));
        AppendByte(hash, useSrgbReads);
        AppendByte(hash, 1); // Encoding version.
        AppendUInt32(hash, width);
        AppendUInt32(hash, height);
        hash.AppendData(payload);
        string role = semantic switch
        {
            TextureSemantic.ColorMap => "color",
            TextureSemantic.NormalMap => "normal",
            TextureSemantic.SpecularMap => "specular",
            _ => throw new ArgumentOutOfRangeException(nameof(semantic))
        };
        return "studio_glb_image_" + role + "_" +
            Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static float SrgbToLinear(float value) => value <= 0.04045f
        ? value / 12.92f
        : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);

    private static float LinearToSrgb(float value)
    {
        value = Math.Clamp(value, 0f, 1f);
        return value <= 0.0031308f
            ? value * 12.92f
            : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }

    private static byte ToByte(float value) =>
        (byte)MathF.Round(Math.Clamp(value, 0f, 1f) * byte.MaxValue);

    private static string SafeNamePart(string? value, string fallback, int maximumLength)
    {
        string result = new((value ?? string.Empty)
            .Select(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'
                ? char.ToLowerInvariant(character)
                : '_')
            .ToArray());
        result = result.Trim('_');
        if (result.Length == 0)
            result = fallback;
        return result.Length <= maximumLength ? result : result[..maximumLength];
    }

    private static void AppendString(IncrementalHash hash, string? value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        AppendUInt32(hash, checked((uint)bytes.Length));
        hash.AppendData(bytes);
    }

    private static void AppendByte(IncrementalHash hash, byte value)
    {
        Span<byte> bytes = stackalloc byte[1];
        bytes[0] = value;
        hash.AppendData(bytes);
    }

    private static void AppendSingle(IncrementalHash hash, float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, BitConverter.SingleToInt32Bits(value));
        hash.AppendData(bytes);
    }

    private static void AppendUInt32(IncrementalHash hash, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static void AppendImage(IncrementalHash hash, XModelImportImage image)
    {
        AppendUInt32(hash, checked((uint)image.Width));
        AppendUInt32(hash, checked((uint)image.Height));
        if (image.RgbaBytes is byte[] bytes)
        {
            hash.AppendData(bytes);
            return;
        }
        Span<byte> chunk = stackalloc byte[4096];
        for (int offset = 0; offset < image.RgbaBytes.Count; offset += chunk.Length)
        {
            int count = Math.Min(chunk.Length, image.RgbaBytes.Count - offset);
            for (int index = 0; index < count; index++)
                chunk[index] = image.RgbaBytes[offset + index];
            hash.AppendData(chunk[..count]);
        }
    }
}
