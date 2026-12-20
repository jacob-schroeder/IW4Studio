using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using MapConverter.Game.IW4.PC.Rules;

namespace MapConverter.Game.IW4.PC.Readers;

internal sealed partial class Iw4PcZone
{
    private MaterialAsset ReadMaterial(int p)
    {
        string? name = String(p);
        var set = (MaterialTechniqueSetAsset?)Asset(p + 80, PcAssetType.TechniqueSet);
        byte textures = B(p + 72), constants = B(p + 73), states = B(p + 74);
        var table = Rows(ArrayAt(p + 84, textures, 12), textures, 12, t =>
        {
            var semantic = (TextureSemantic)B(t + 7);
            if (semantic == TextureSemantic.WaterMap)
                throw new NotSupportedException($"PC water simulation in material '{name}' requires conversion.");
            return new MaterialTextureDef
            {
                NameHash = U32(t), NameStart = B(t + 4), NameEnd = B(t + 5),
                SamplerState = (MaterialSamplerState)B(t + 6), Semantic = semantic, Image = Image(t + 8)
            };
        });
        int literals = ArrayAt(p + 88, constants, 32, 16);
        var bits = Rows(ArrayAt(p + 92, states, 8), states, 8,
            s => new GfxStateBits { LoadBits = [U32(s), U32(s + 4)] });
        var flags = (MaterialGameFlags)B(p + 4);
        return new MaterialAsset
        {
            Info = new MaterialInfo { Name = name, GameFlags = flags, SortKey = (MaterialSortKey)B(p + 5),
                TextureAtlasRowCount = B(p + 6), TextureAtlasColumnCount = B(p + 7),
                SurfaceTypeBits = (MaterialSurfaceTypeBits)U32(p + 16) },
            StateBitsEntries = Iw4PcMaterialRules.StateEntries(Bytes(p + 24, 48), bits),
            TextureCount = textures, ConstantCount = constants, StateBitsCount = states,
            StateFlags = Iw4PcMaterialRules.StateFlags(B(p + 75)),
            CameraRegion = Iw4PcMaterialRules.CameraRegion(B(p + 76), flags),
            TechniqueSet = set, RuntimeTechniqueSlotStateBits = Iw4PcMaterialRules.RuntimeStateIds(set),
            Textures = table,
            Constants = Rows(literals, constants, 32, c => new MaterialConstantDef
            {
                NameHash = U32(c), NameBytes = Bytes(c + 4, 12).ToArray(),
                Literal = new MaterialVec4(F32(c + 16), F32(c + 20), F32(c + 24), F32(c + 28))
            }),
            StateBits = bits
        };
    }

    // D3D9 declarations, programs and pass arguments occupy PC stream space. Only
    // the name and vertex layout cross the platform boundary to the native PS3 set.
    private MaterialTechniqueSetAsset ReadTechniqueSet(int p)
    {
        string? name = String(p);
        for (int i = 0; i < 48; i++)
        {
            int field = p + 12 + i * 4;
            if (U32(field) != Following) continue;
            int technique = Take(8);
            int count = U16(technique + 6);
            int passes = Take(count * 20);
            for (int j = 0; j < count; j++)
            {
                int pass = passes + j * 20;
                Asset(pass, PcAssetType.VertexDecl);
                Asset(pass + 4, PcAssetType.VertexShader);
                Asset(pass + 8, PcAssetType.PixelShader);
                int argCount = B(pass + 12) + B(pass + 13) + B(pass + 14);
                int args = ArrayAt(pass + 16, argCount, 8);
                for (int k = 0; k < argCount; k++)
                {
                    int arg = args + k * 8;
                    if (U16(arg) is 1 or 7) ArrayAt(arg + 4, 4, 4);
                }
            }
            String(technique);
        }
        return new MaterialTechniqueSetAsset { Name = name, WorldVertexFormat = (MaterialWorldVertexFormat)B(p + 4) };
    }

    private string ReadShader(int p)
    {
        string? name = String(p);
        ArrayAt(p + 8, U16(p + 12), 4);
        return name ?? string.Empty;
    }

    private GfxImageAsset ReadImage(int p)
    {
        string name = String(p + 28) ?? throw new InvalidDataException("Unnamed PC image.");
        int def = ArrayAt(p, 1, 16, block: 0);
        int size = def == 0 ? 0 : I32(def + 12);
        if (size != 0)
        {
            int pixels = Take(size, 1, 0);
            return images.Embedded(name, U16(p + 20), U16(p + 22), B(p + 4) == 5,
                B(def), I32(def + 8), (ImageCategory)B(p + 6), Bytes(pixels, size));
        }
        return images.FromArchive(name, (TextureSemantic)B(p + 5), B(p + 7) != 0);
    }
}
