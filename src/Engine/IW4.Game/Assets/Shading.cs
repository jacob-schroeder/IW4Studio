using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Game.Assets.TechniqueSet
{
    public sealed record MaterialTechniqueSlot(MaterialTechniqueType Type, XPointer<MaterialTechniqueAsset> Pointer,
        MaterialTechniqueAsset? Technique)
    {
        public int Index => (int)Type;
    }

    public sealed class MaterialTechniqueSetAsset : BaseAsset
    {
        public const int SerializedSize = 156;
        public override XAssetType SerializedAssetType => XAssetType.Techset;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public MaterialWorldVertexFormat WorldVertexFormat { get; init; }
        public IReadOnlyList<MaterialTechniqueSlot> TechniqueSlots { get; init; } = [];
    }

    public sealed class MaterialTechniqueAsset
    {
        public const int SerializedSize = 8;
        public int Offset { get; init; }
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public MaterialTechniqueFlags Flags { get; init; }
        public ushort PassCount { get; init; }
        public IReadOnlyList<MaterialPassAsset> Passes { get; init; } = [];
    }

    public sealed class MaterialPassAsset
    {
        public const int SerializedSize = 24;
        public int Offset { get; init; }
        public XPointer<MaterialVertexDeclarationAsset> VertexDeclPointer { get; init; }
        public XPointer<MaterialShaderAsset> VertexShaderPointer { get; init; }
        public XPointer<MaterialShaderAsset> PixelShaderPointer { get; init; }  public byte PerPrimArgCount { get; init; }
        public byte PerObjArgCount { get; init; }  public byte StableArgCount { get; init; }
        public MaterialCustomSamplerFlags CustomSamplerFlags { get; init; }
        public MaterialPrecompiledVertexShader PrecompiledVertexShader { get; init; }
        public XPointer<MaterialShaderArgumentAsset[]> ArgsPointer { get; init; }
        public MaterialVertexDeclarationAsset? VertexDeclaration { get; set; }
        public MaterialShaderAsset? VertexShader { get; set; }  public MaterialShaderAsset? PixelShader { get; set; }
        public IReadOnlyList<MaterialShaderArgumentAsset> Args { get; set; } = [];

        public Range GetArgumentRange(MaterialUpdateFrequency frequency)
        {
            int objects = PerPrimArgCount, stable = objects + PerObjArgCount, end = stable + StableArgCount;
            if (frequency == MaterialUpdateFrequency.PerPrimitive) return 0..objects;
            if (frequency == MaterialUpdateFrequency.PerObject) return objects..stable;
            if (frequency == MaterialUpdateFrequency.Rarely) return stable..end;
            if (frequency == MaterialUpdateFrequency.Custom) return end..end;
            throw new ArgumentOutOfRangeException(nameof(frequency));
        }
    }

    public sealed class MaterialShaderAsset : BaseAsset
    {
        public const int PixelShaderSerializedSize = 24, VertexShaderSerializedSize = 12, ShaderLoadDefSerializedSize = 8;
        // The asset pool determines the shader kind. The serialized root has no kind field.
        public MaterialShaderKind Kind { get; init; }
        public override XAssetType SerializedAssetType => Kind is MaterialShaderKind.Pixel or MaterialShaderKind.Vertex
            ? GetAssetType(Kind) : throw new InvalidOperationException($"Unsupported material shader kind {Kind}.");
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public override string? SerializedAssetName => Name;
        public XPointer<MaterialShaderBytecode> DataPointer { get; init; }  public uint DataSize { get; init; }
        // Preserve pixel shader bytes +0x0C through +0x17 verbatim. Vertex roots end after DataSize.
        public byte[] LoadDefTail { get; init; } = [];
        private AssetByteBuffer _data;
        public byte[]? Data { get => _data.GetWritableBytes(); init => _data = new(value); }
        internal ReadOnlyMemory<byte>? DataMemory { get => _data.Memory; init => _data = new(value); }

        public static XAssetType GetAssetType(MaterialShaderKind kind)
        {
            if (kind == MaterialShaderKind.Pixel) return XAssetType.PixelShader;
            if (kind == MaterialShaderKind.Vertex) return XAssetType.VertexShader;
            throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        public static int GetSerializedSize(MaterialShaderKind kind) =>
            GetAssetType(kind) == XAssetType.VertexShader ? VertexShaderSerializedSize : PixelShaderSerializedSize;

        public static int GetLoadDefTailSize(MaterialShaderKind kind) =>
            GetSerializedSize(kind) - (ShaderLoadDefSerializedSize + sizeof(uint));
    }
}

namespace IW4.Game.Assets.Material
{
    // The slot is implicit in the 37-entry table. Each byte stores only the base index into the state table.
    public readonly record struct MaterialStateBitsEntry(byte StateBitsIndex);

    public union MaterialTextureDefInfo(GfxImageAsset?, MaterialWater?);

    public sealed class MaterialInfo
    {
        public const int SerializedSize = 24;
        public XString NamePointer { get; init; }  public string? Name { get; init; }
        public MaterialGameFlags GameFlags { get; init; }
        public MaterialSortKey SortKey { get; init; }
        public byte TextureAtlasRowCount { get; init; }  public byte TextureAtlasColumnCount { get; init; }
        // The global material sort rebuilds this key after loading.
        public GfxDrawSurf DrawSurf { get; set; }
        public MaterialSurfaceTypeBits SurfaceTypeBits { get; init; }
        public ushort HashIndex { get; init; }  public ushort Pad16 { get; init; }
    }

    public sealed class MaterialTextureDef
    {
        public const int SerializedSize = 12;
        public uint NameHash { get; init; }
        public byte NameStart { get; init; }  public byte NameEnd { get; init; }
        public MaterialSamplerState SamplerState { get; init; }
        public TextureSemantic Semantic { get; init; }
        public XPointerReference DataPointer { get; init; }

        public MaterialTextureDefInfo Data
        {
            get;
            init
            {
                if (value is not null)
                    field = field is null ? value :
                        throw new InvalidOperationException("A material texture can have only one resolved payload.");
            }
        }

        public GfxImageAsset? Image
        {
            get => Data is GfxImageAsset payload ? payload : null;
            init => Data = value;
        }

        public MaterialWater? Water
        {
            get => Data is MaterialWater payload ? payload : null;
            init => Data = value;
        }
    }

    public sealed class MaterialAsset : BaseAsset
    {
        public const int SerializedSize = 168, TechniqueSlotCount = (int)MaterialTechniqueType.Count;
        private IReadOnlyList<ushort> initial = [], runtime = [];
        public override XAssetType SerializedAssetType => XAssetType.Material;
        public override string? SerializedAssetName => Info.Name;
        public MaterialInfo Info { get; init; } = new();
        public IReadOnlyList<MaterialStateBitsEntry> StateBitsEntries { get; init; } = [];
        public byte TextureCount { get; init; }  public byte ConstantCount { get; init; }
        public byte StateBitsCount { get; init; }
        public MaterialStateFlags StateFlags { get; init; }
        public GfxCameraRegionType CameraRegion { get; init; }
        // Zero selects this material. Otherwise the array at +0xA4 gives the layers in streaming order.
        public byte LayerCount { get; init; }  public byte Pad43 { get; init; }
        public IReadOnlyList<ushort> InlineTechniqueSlotStateBits { get => initial; init => initial = value; }
        public ushort Pad8E { get; init; }
        public XPointerReference RuntimeTechniqueSlotStateBitsPointer { get; init; }
        public IReadOnlyList<ushort> RuntimeTechniqueSlotStateBits { get => runtime; init => runtime = value; }
        public XPointer<MaterialTechniqueSetAsset> TechniqueSetPointer { get; init; }
        public MaterialTechniqueSetAsset? TechniqueSet { get; init; }
        public XPointerReference TextureTablePointer { get; init; }
        public IReadOnlyList<MaterialTextureDef> Textures { get; init; } = [];
        public XPointerReference ConstantTablePointer { get; init; }
        public IReadOnlyList<MaterialConstantDef> Constants { get; init; } = [];
        public XPointerReference StateBitsPointer { get; init; }  public IReadOnlyList<GfxStateBits> StateBits { get; init; } = [];
        public XPointerReference SubMaterialNamesPointer { get; init; }
        public IReadOnlyList<MaterialLayerName> SubMaterialNames { get; init; } = [];

        internal void SetTechniqueSlotStateId(int slotIndex, int passIndex, ushort stateId)
        {
            if ((uint)slotIndex >= TechniqueSlotCount) throw new ArgumentOutOfRangeException(nameof(slotIndex));
            if ((uint)passIndex > 1) throw new ArgumentOutOfRangeException(nameof(passIndex));
            ref var pass = ref (passIndex == 0 ? ref initial : ref runtime);
            var copy = new ushort[TechniqueSlotCount];
            int passCount = System.Math.Min(copy.Length, pass.Count);
            for (int i = 0; i < passCount; ++i) copy[i] = pass[i];
            copy[slotIndex] = stateId;
            pass = Array.AsReadOnly(copy);
        }
    }
}
