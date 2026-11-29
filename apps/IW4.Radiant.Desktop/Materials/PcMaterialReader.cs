using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Material;

namespace IW4.Radiant.Desktop.Materials;

// CoD4 PC raw/materials files store MaterialRaw (0x40 bytes) followed by
// offset-based texture/constant tables and NUL-terminated strings.
internal static class PcMaterialReader
{
    internal static MaterialSource Read(string path, string name,
        Func<string, (string ImagePath, string? IwdPath)?> resolveImage, string? editorPath = null)
    {
        byte[] data = File.ReadAllBytes(path);
        MaterialSource material = ReadCore(path, name, resolveImage, data);
        if (editorPath is null || !HasEditorMaterial(data)) return material;
        try
        {
            MaterialSource editor = ReadCore(editorPath, name, resolveImage, File.ReadAllBytes(editorPath));
            return editor.PreviewDefinitionAvailable ? editor with { Cod4SourcePath = path, GameMaterial = material } : material;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or NotSupportedException)
        {
            return material;
        }
    }

    internal static bool UsesEditorMaterial(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < 0x14) return false;
        stream.Position = 0x12;
        Span<byte> flags = stackalloc byte[2];
        stream.ReadExactly(flags);
        return (BinaryPrimitives.ReadUInt16LittleEndian(flags) & 0x1000) != 0;
    }

    private static bool HasEditorMaterial(byte[] data) => data.Length >= 0x14 &&
        (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x12, 2)) & 0x1000) != 0;

    private static MaterialSource ReadCore(string path, string name,
        Func<string, (string ImagePath, string? IwdPath)?> resolveImage, byte[] data)
    {
        if (data.Length < 0x40)
            throw Invalid("material header is truncated");

        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
        string String(uint offset)
        {
            if (offset < 0x40 || offset >= data.Length)
                throw Invalid("string offset is outside the material");
            int start = checked((int)offset);
            int end = Array.IndexOf(data, (byte)0, start);
            if (end < 0)
                throw Invalid("material string is unterminated");
            return Encoding.ASCII.GetString(data, start, end - start);
        }

        string storedName = String(U32(0));
        if (string.IsNullOrWhiteSpace(storedName))
            throw Invalid("material name is empty");
        string referenceImage = U32(4) == 0 ? "" : String(U32(4));
        byte gameFlags = data[8];
        byte sortKey = data[9];
        var settings = new Cod4RawSettings(data[0x0a], data[0x0b],
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(0x0c, 4)), data[0x10], data[0x11],
            U16(0x12), U32(0x14), U16(0x18), U16(0x1a),
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(0x1c, 4)), U32(0x20), U32(0x24));
        int surfaceIndex = (int)((U32(0x20) >> 20) & 0x1f);
        if (surfaceIndex > 30)
            throw Invalid("surface type is out of range");
        MaterialSurfaceTypeBits surfaceType = surfaceIndex == 0 ? MaterialSurfaceTypeBits.None :
            (MaterialSurfaceTypeBits)(1u << (surfaceIndex - 1));
        int textureCount = U16(0x30);
        int constantCount = U16(0x32);
        string techniqueSet = String(U32(0x34));
        int textureOffset = Table(U32(0x38), textureCount, 12);
        int constantOffset = Table(U32(0x3c), constantCount, 20);

        string? colorImage = null, normalImage = null, specularImage = null, detailImage = null;
        var textureBindings = new List<Cod4TextureBinding>(textureCount);
        MaterialSamplerState colorSampler = MaterialSamplerState.FilterLinear | MaterialSamplerState.MipMapLinear;
        MaterialSamplerState normalSampler = colorSampler, specularSampler = colorSampler, detailSampler = colorSampler;
        for (int index = 0; index < textureCount; index++)
        {
            int row = textureOffset + index * 12;
            string role = String(U32(row));
            MaterialSamplerState sampler = (MaterialSamplerState)data[row + 4];
            byte semantic = data[row + 5];
            // A waterMap row points to a WaterDef, not an image name.
            if (semantic == 11)
            {
                textureBindings.Add(new Cod4TextureBinding(role, semantic, null, sampler, null));
                continue;
            }
            uint imageOffset = U32(row + 8);
            if (imageOffset == 0)
            {
                textureBindings.Add(new Cod4TextureBinding(role, semantic, null, sampler, null));
                continue;
            }
            string image = String(imageOffset);
            (string ImagePath, string? IwdPath)? imageFile = resolveImage(image);
            MaterialSource? imageSource = imageFile is null ? null : new MaterialSource(name + "\0" + role,
                imageFile.Value.ImagePath, false, sampler) { IwdPath = imageFile.Value.IwdPath };
            textureBindings.Add(new Cod4TextureBinding(role, semantic, image, sampler, imageSource));
            if (role == "colorMap" || semantic == 2 && colorImage is null)
            {
                colorImage = image;
                colorSampler = sampler;
            }
            else if (role == "normalMap") { normalImage = image; normalSampler = sampler; }
            else if (role == "specularMap") { specularImage = image; specularSampler = sampler; }
            else if (role == "detailMap") { detailImage = image; detailSampler = sampler; }
        }

        Vector3 tint = Vector3.One;
        Vector2 detailScale = Vector2.One;
        var constantBindings = new List<Cod4ConstantBinding>(constantCount);
        for (int index = 0; index < constantCount; index++)
        {
            int row = constantOffset + index * 20;
            string constant = String(U32(row));
            float x = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(row + 4, 4));
            float y = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(row + 8, 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(row + 12, 4));
            float w = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(row + 16, 4));
            constantBindings.Add(new Cod4ConstantBinding(constant, new Vector4(x, y, z, w)));
            if (constant == "colorTint" && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
                tint = new Vector3(x, y, z);
            else if (constant == "detailScale" && float.IsFinite(x) && float.IsFinite(y))
                detailScale = new Vector2(x, y);
        }

        bool builtInWhite = colorImage == MaterialSource.BuiltInWhiteImage;
        (string ImagePath, string? IwdPath)? previewImage = colorImage is null || builtInWhite ? null : resolveImage(colorImage);
        if (!builtInWhite) previewImage ??= resolveImage(referenceImage);
        MaterialSource? Preview(string? image, MaterialSamplerState sampler, string role)
        {
            (string ImagePath, string? IwdPath)? imageFile = image is null ? null : resolveImage(image);
            return imageFile is null ? null : new MaterialSource(name + "\0" + role,
                imageFile.Value.ImagePath, false, sampler) { IwdPath = imageFile.Value.IwdPath };
        }

        return new MaterialSource(name, previewImage?.ImagePath ?? "",
            (gameFlags & (byte)MaterialGameFlags.Sky) != 0, colorSampler)
        {
            Cod4SourcePath = path,
            Cod4Textures = textureBindings,
            Cod4Constants = constantBindings,
            Cod4StoredName = storedName,
            Cod4Settings = settings,
            UsesBuiltInWhiteImage = builtInWhite,
            IwdPath = previewImage?.IwdPath,
            TechniqueSet = techniqueSet,
            // Several drawable SDK materials also use the tools technique.
            IsEditorOnly = techniqueSet == "tools" &&
                ((CollisionSurfaceFlags)U32(0x20)).HasFlag(CollisionSurfaceFlags.NoDraw),
            ColorTint = tint,
            Surface = ReadSurface(U32(0x28), U32(0x2c), sortKey),
            GameFlags = (MaterialGameFlags)gameFlags,
            SurfaceTypeBits = surfaceType,
            NormalMap = Preview(normalImage, normalSampler, "normalMap"),
            SpecularMap = Preview(specularImage, specularSampler, "specularMap"),
            DetailMap = Preview(detailImage, detailSampler, "detailMap"),
            DetailScale = detailScale,
            PreviewDefinitionAvailable = previewImage is not null || builtInWhite
        };

        int Table(uint offset, int count, int stride)
        {
            if (count == 0) return 0;
            if (offset < 0x40 || (ulong)offset + (ulong)count * (ulong)stride > (ulong)data.Length)
                throw Invalid("table is outside the material");
            return checked((int)offset);
        }
        InvalidDataException Invalid(string reason) => new($"PC material '{path}': {reason}.");
    }

    private static MaterialSurfaceState ReadSurface(uint word0, uint word1, int sortKey)
    {
        // MaterialRaw.refStateBits are the initial state. Technique state maps may
        // override them for individual passes; preview uses only this raw base state.
        GfxAlphaTest? alphaTest = (word0 & 0x3800) switch
        {
            0 or 0x800 => null,
            0x1000 => GfxAlphaTest.GreaterThanZero,
            0x2000 => GfxAlphaTest.LessThan128,
            0x3000 => GfxAlphaTest.GreaterThanOrEqualTo128,
            _ => throw new NotSupportedException("PC material has an unsupported base alpha test.")
        };
        GfxCullFace cullFace = (word0 & 0xc000) switch
        {
            0x4000 => GfxCullFace.None,
            0x8000 => GfxCullFace.Back,
            0xc000 => GfxCullFace.Front,
            _ => throw new NotSupportedException("PC material has an unsupported base cull mode.")
        };
        uint operation = (word0 >> 8) & 7;
        uint source = word0 & 15;
        uint destination = (word0 >> 4) & 15;
        if (operation > (uint)GfxBlendOperation.Maximum || source > (uint)GfxBlend.InverseDestinationColor ||
            destination > (uint)GfxBlend.InverseDestinationColor)
            throw new NotSupportedException("PC material has an unsupported base blend mode.");
        return new MaterialSurfaceState((GfxBlendOperation)operation, (GfxBlend)source,
            (GfxBlend)destination, alphaTest, (word1 & 1) != 0, sortKey)
        {
            CullFace = cullFace,
            DepthTest = (word1 & 0xe) switch
            {
                0 => GfxDepthTest.Always,
                2 => null,
                4 => GfxDepthTest.Less,
                8 => GfxDepthTest.Equal,
                12 => GfxDepthTest.LessThanOrEqual,
                _ => throw new NotSupportedException("PC material has an unsupported base depth test.")
            },
            PolygonOffset = (GfxPolygonOffset)((word1 >> 4) & 3)
        };
    }
}
