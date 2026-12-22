using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;

namespace IW4.Game.Assets.GfxMap;

public sealed class GfxWorldAsset : BaseAsset
{
    public const int SerializedSize = 648;
    public override XAssetType SerializedAssetType => XAssetType.GfxMap;
    public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
    public override string? SerializedAssetName => Name;
    public XPointer<string> BaseNamePointer { get; init; }  public string? BaseName { get; init; }
    public int PlaneCount { get; init; }  public int NodeCount { get; init; }
    public int SurfaceCount { get; init; }
    public uint SkyCount { get; init; }
    public XPointer<GfxSky[]> SkiesPointer { get; init; }  public IReadOnlyList<GfxSky> Skies { get; init; } = [];
    // Shadow geometry starts at the sun index. The first non-sun candidate follows it.
    public int SunPrimaryLightIndex { get; init; }  public int PrimaryLightCount { get; init; }
    public int SortKeyLitDecal { get; init; }  public int SortKeyEffectDecal { get; init; }
    public int SortKeyEffectAuto { get; init; }  public int SortKeyDistortion { get; init; }
    public GfxWorldDpvsPlanes DpvsPlanes { get; init; } = new();
    public XPointer<GfxCellTreeCount[]> CellTreeCountsPointer { get; init; }
    public IReadOnlyList<GfxCellTreeCount> CellTreeCounts { get; init; } = [];
    public XPointer<GfxAabbTree[]> CellTreesPointer { get; init; }  public IReadOnlyList<GfxCellTree> CellTrees { get; init; } = [];
    public XPointer<GfxCell[]> CellsPointer { get; init; }  public IReadOnlyList<GfxCell> Cells { get; init; } = [];
    public GfxWorldDraw WorldDraw { get; init; } = new();
    public GfxLightGrid LightGrid { get; init; } = new();
    public int ModelCount { get; init; }
    public XPointer<GfxBrushModel[]> ModelsPointer { get; init; }  public IReadOnlyList<GfxBrushModel> Models { get; init; } = [];
    // Despite the historical names, the bounds at +0xE4 store the midpoint in Mins and the half-size in Maxs.
    public IReadOnlyList<float> Mins { get; init; } = [];  public IReadOnlyList<float> Maxs { get; init; } = [];
    public uint Checksum { get; init; }
    public int MaterialMemoryCount { get; init; }
    public XPointer<MaterialMemory[]> MaterialMemoryPointer { get; init; }
    public IReadOnlyList<MaterialMemory> MaterialMemory { get; init; } = [];
    public Sunflare Sun { get; init; } = new();
    public IReadOnlyList<float> OutdoorLookupMatrix { get; init; } = [];
    public XPointer<GfxImageAsset> OutdoorImagePointer { get; init; }  public GfxImageAsset? OutdoorImage { get; init; }
    public XPointer<uint[]> CellCasterBitsPointer { get; init; }  public IReadOnlyList<uint> CellCasterBits { get; init; } = [];
    public XPointer<uint[]> CellCasterBits2Pointer { get; init; }  public IReadOnlyList<uint> CellCasterBits2 { get; init; } = [];
    public XPointer<GfxSceneDynModel[]> SceneDynModelPointer { get; init; }
    public IReadOnlyList<GfxSceneDynModel> SceneDynModels { get; init; } = [];
    public XPointer<GfxSceneDynBrush[]> SceneDynBrushPointer { get; init; }
    public IReadOnlyList<GfxSceneDynBrush> SceneDynBrushes { get; init; } = [];
    public XPointer<uint[]> PrimaryLightEntityShadowVisPointer { get; init; }
    public IReadOnlyList<uint> PrimaryLightEntityShadowVis { get; init; } = [];
    public XPointer<uint[]> PrimaryLightDynEntShadowVis0Pointer { get; init; }
    public IReadOnlyList<uint> PrimaryLightDynEntShadowVis0 { get; init; } = [];
    public XPointer<uint[]> PrimaryLightDynEntShadowVis1Pointer { get; init; }
    public IReadOnlyList<uint> PrimaryLightDynEntShadowVis1 { get; init; } = [];
    public XPointer<byte[]> PrimaryLightForModelDynEntPointer { get; init; }
    public IReadOnlyList<byte> PrimaryLightForModelDynEnt { get; init; } = [];
    public XPointer<GfxShadowGeometry[]> ShadowGeomPointer { get; init; }
    public IReadOnlyList<GfxShadowGeometry> ShadowGeom { get; init; } = [];
    public XPointer<GfxLightRegion[]> LightRegionPointer { get; init; }
    public IReadOnlyList<GfxLightRegion> LightRegions { get; init; } = [];
    public GfxWorldDpvsStatic Dpvs { get; init; } = new();  public GfxWorldDpvsDynamic DpvsDyn { get; init; } = new();
    public uint MapVertexChecksum { get; init; }  public uint HeroOnlyLightCount { get; init; }
    public XPointer<GfxHeroOnlyLight[]> HeroOnlyLightsPointer { get; init; }
    public IReadOnlyList<GfxHeroOnlyLight> HeroOnlyLights { get; init; } = [];
    public FogTypesAllowed FogTypesAllowed { get; init; }
    public IReadOnlyList<byte> Pad279To27B { get; init; } = [];
    // Each alternating upload arena reserves an extra 0x1000 bytes beyond its usable capacity.
    public int FragmentProgramUploadCapacity { get; init; }
    public XPointer<byte[]> FragmentProgramUploadArenaAPointer { get; init; }
    public IReadOnlyList<byte> FragmentProgramUploadArenaA { get; init; } = [];
    public XPointer<byte[]> FragmentProgramUploadArenaBPointer { get; init; }
    public IReadOnlyList<byte> FragmentProgramUploadArenaB { get; init; } = [];
}

public sealed class Sunflare
{
    public const int SerializedSize = 96;
    public uint HasValidDataRaw { get; init; }
    public bool HasValidData => HasValidDataRaw > 0;
    public XPointer<MaterialAsset> SpriteMaterialPointer { get; init; }  public MaterialAsset? SpriteMaterial { get; init; }
    public XPointer<MaterialAsset> FlareMaterialPointer { get; init; }  public MaterialAsset? FlareMaterial { get; init; }
    public float SpriteSize { get; init; }  public float FlareMinSize { get; init; }
    public float FlareMinDot { get; init; }  public float FlareMaxSize { get; init; }
    public float FlareMaxDot { get; init; }  public float FlareMaxAlpha { get; init; }
    public int FlareFadeInTime { get; init; }  public int FlareFadeOutTime { get; init; }
    public float BlindMinDot { get; init; }  public float BlindMaxDot { get; init; }
    public float BlindMaxDarken { get; init; }
    public int BlindFadeInTime { get; init; }  public int BlindFadeOutTime { get; init; }
    public float GlareMinDot { get; init; }  public float GlareMaxDot { get; init; }
    public float GlareMaxLighten { get; init; }
    public int GlareFadeInTime { get; init; }  public int GlareFadeOutTime { get; init; }
    public IReadOnlyList<float> SunFxPosition { get; init; } = [];

    public static uint EncodeHasValidData(bool enabled) => GfxLightGrid.EncodeHasLightRegions(enabled);
}

public sealed class GfxLightGrid
{
    public const int SerializedSize = 56;
    public uint HasLightRegionsRaw { get; init; }
    public bool HasLightRegions => HasLightRegionsRaw >> 24 != 0;
    public uint SunPrimaryLightIndex { get; init; }
    public IReadOnlyList<ushort> Mins { get; init; } = [];  public IReadOnlyList<ushort> Maxs { get; init; } = [];
    public GfxLightGridHorizontalAxis RowAxis { get; init; }  public GfxLightGridHorizontalAxis ColAxis { get; init; }
    public XPointer<ushort[]> RowDataStartPointer { get; init; }  public IReadOnlyList<ushort> RowDataStart { get; init; } = [];
    public uint RawRowDataSize { get; init; }
    public XPointer<byte[]> RawRowDataPointer { get; init; }  public IReadOnlyList<byte> RawRowData { get; init; } = [];
    public uint EntryCount { get; init; }
    public XPointer<GfxLightGridEntry[]> EntriesPointer { get; init; }
    public IReadOnlyList<GfxLightGridEntry> Entries { get; init; } = [];
    public uint ColorCount { get; init; }
    public XPointer<GfxLightGridColors[]> ColorsPointer { get; init; }
    public IReadOnlyList<GfxLightGridColors> Colors { get; init; } = [];

    public static uint EncodeHasLightRegions(bool enabled) => enabled ? 1u << 24 : 0;
}

public sealed class GfxWorldVertexData
{
    public const int SerializedSize = 12;
    // The loader records the block address here until renderer post-load translates it to a buffer and offset.
    public XPointer<byte[]> VerticesPointer { get; init; }  public XBlockAddress? VerticesAddress { get; init; }
    public IReadOnlyList<byte> PackedVertices { get; init; } = [];
    public int WorldVbHandle { get; init; }  public int WorldVbOffset { get; init; }
}

public sealed class GfxWorldVertexLayerData
{
    public const int SerializedSize = 12;
    // The local-memory helper consumes this PHYSICAL address before Event20 binds the layer stream.
    public XPointer<byte[]> DataPointer { get; init; }  public XBlockAddress? DataAddress { get; init; }
    public IReadOnlyList<byte> PackedLayerData { get; init; } = [];
    public int LayerVbHandle { get; init; }  public int LayerVbOffset { get; init; }
}

public sealed class GfxWorldDraw
{
    public const int SerializedSize = 84;
    private IReadOnlyList<GfxTexture> probes = [], primary = [], secondary = [];
    // This is the staging root at GfxWorld +0x50. The GfxMap pool slot owns the runtime identity.
    public XBlockAddress? StagingAddress { get; init; }
    public uint ReflectionProbeCount { get; init; }
    public XPointer<GfxImageAsset[]> ReflectionProbeImagesPointer { get; init; }
    public IReadOnlyList<XPointer<GfxImageAsset>> ReflectionProbeImagePointers { get; init; } = [];
    public IReadOnlyList<GfxImageAsset?> ReflectionProbeImages { get; init; } = [];
    public XPointer<GfxReflectionProbe[]> ReflectionProbeOriginsPointer { get; init; }
    public IReadOnlyList<GfxReflectionProbe> ReflectionProbeOrigins { get; init; } = [];
    public XPointer<GfxTexture[]> ReflectionProbeTexturesPointer { get; init; }
    public XBlockAddress? ReflectionProbeTexturesAddress { get; init; }
    // Each runtime texture copies the first 0x18 bytes of its probe image and retains no image pointer.
    public IReadOnlyList<GfxTexture> ReflectionProbeTextures { get => probes; init => probes = CopyRows(value); }
    public int LightmapCount { get; init; }
    public XPointer<GfxLightmapArray[]> LightmapsPointer { get; init; }
    public IReadOnlyList<GfxLightmapArray> Lightmaps { get; init; } = [];
    public XPointer<GfxTexture[]> LightmapPrimaryTexturesPointer { get; init; }
    public XBlockAddress? LightmapPrimaryTexturesAddress { get; init; }
    public IReadOnlyList<GfxTexture> LightmapPrimaryTextures { get => primary; init => primary = CopyRows(value); }
    public XPointer<GfxTexture[]> LightmapSecondaryTexturesPointer { get; init; }
    public XBlockAddress? LightmapSecondaryTexturesAddress { get; init; }
    public IReadOnlyList<GfxTexture> LightmapSecondaryTextures { get => secondary; init => secondary = CopyRows(value); }
    // World loading clears both serialized image cells before reusing them as non-owning override caches.
    public XPointer<GfxImageAsset> LightmapOverridePrimaryPointer { get; init; }
    public GfxImageAsset? LightmapOverridePrimary { get; init; }
    public XPointer<GfxImageAsset> LightmapOverrideSecondaryPointer { get; init; }
    public GfxImageAsset? LightmapOverrideSecondary { get; init; }
    public uint VertexCount { get; init; }
    public GfxWorldVertexData VertexData { get; init; } = new();
    public uint VertexLayerDataSize { get; init; }
    public GfxWorldVertexLayerData VertexLayerData { get; init; } = new();
    public int IndexCount { get; init; }
    public XPointer<ushort[]> IndicesPointer { get; init; }  public IReadOnlyList<ushort> Indices { get; init; } = [];
    public int IndexBufferRaw { get; init; }

    private static IReadOnlyList<GfxTexture> CopyRows(IReadOnlyList<GfxTexture>? textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        var rows = textures.ToArray();
        foreach (var row in rows)
            if (row is null)
                throw new ArgumentException("Runtime GfxTexture collections cannot contain null rows.", nameof(textures));
        return Array.AsReadOnly(rows);
    }

    internal void ApplyRuntimeTextures(IReadOnlyList<GfxTexture> reflectionProbeTextures,
        IReadOnlyList<GfxTexture> lightmapPrimaryTextures, IReadOnlyList<GfxTexture> lightmapSecondaryTextures)
    {
        probes = CopyRows(reflectionProbeTextures);
        primary = CopyRows(lightmapPrimaryTextures);
        secondary = CopyRows(lightmapSecondaryTextures);
    }
}

public sealed class GfxWorldDpvsPlanes
{
    public const int SerializedSize = 16;
    public int CellCount { get; init; }
    public XPointer<DpvsPlane[]> PlanesPointer { get; init; }  public IReadOnlyList<DpvsPlane> Planes { get; init; } = [];
    public XPointer<ushort[]> NodesPointer { get; init; }  public IReadOnlyList<ushort> Nodes { get; init; } = [];
    public XPointer<uint[]> SceneEntCellBitsPointer { get; init; }  public IReadOnlyList<uint> SceneEntCellBits { get; init; } = [];
}

public sealed class GfxWorldDpvsDynamic
{
    public const int SerializedSize = 48;
    public IReadOnlyList<uint> DynEntClientWordCount { get; init; } = [];
    public IReadOnlyList<uint> DynEntClientCount { get; init; } = [];
    public IReadOnlyList<XPointer<uint[]>> DynEntCellBitsPointers { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<uint>> DynEntCellBits { get; init; } = [];
    public IReadOnlyList<XPointer<byte[]>> DynEntVisDataPointers { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<byte>> DynEntVisData { get; init; } = [];
}

public sealed class GfxWorldDpvsStatic
{
    public const int SerializedSize = 104;
    public uint SModelCount { get; init; }  public uint StaticSurfaceCount { get; init; }
    public uint LitSurfsBegin { get; init; }  public uint LitSurfsEnd { get; init; }
    public IReadOnlyList<uint> VisibilityCounts { get; init; } = [];
    public IReadOnlyList<XPointer<uint[]>> SModelVisDataPointers { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<uint>> SModelVisData { get; init; } = [];
    public IReadOnlyList<XPointer<uint[]>> SurfaceVisDataPointers { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<uint>> SurfaceVisData { get; init; } = [];
    public XPointer<ushort[]> SortedSurfIndexPointer { get; init; }  public XBlockAddress? SortedSurfIndexAddress { get; init; }
    public IReadOnlyList<ushort> SortedSurfIndex { get; set; } = [];
    public XPointer<GfxStaticModelInst[]> SModelInstsPointer { get; init; }
    public IReadOnlyList<GfxStaticModelInst> SModelInsts { get; init; } = [];
    public XPointer<GfxSurface[]> SurfacesPointer { get; init; }  public XBlockAddress? SurfacesAddress { get; init; }
    public IReadOnlyList<GfxSurface> Surfaces { get; set; } = [];
    // Surface sorting changes the runtime order. Use this map to recover the authored index for each slot.
    public IReadOnlyList<int> AuthoredSurfaceIndexByRuntimeSlot { get; set; } = [];
    public XPointer<GfxSurfaceBounds[]> SurfaceBoundsPointer { get; init; }
    public XBlockAddress? SurfaceBoundsAddress { get; init; }
    public IReadOnlyList<GfxSurfaceBounds> SurfaceBounds { get; set; } = [];
    public XPointer<GfxStaticModelDrawInst[]> SModelDrawInstsPointer { get; init; }
    public IReadOnlyList<GfxStaticModelDrawInst> SModelDrawInsts { get; init; } = [];
    public XPointer<GfxMapDrawSurf[]> SurfaceMaterialsPointer { get; init; }
    public XBlockAddress? SurfaceMaterialsAddress { get; init; }
    // The PS3 post-load sort rebuilds these draw keys from the surface materials.
    public IReadOnlyList<GfxMapDrawSurf> SurfaceMaterials { get; set; } = [];
    public XPointer<uint[]> SurfaceCastsSunShadowPointer { get; init; }
    public XBlockAddress? SurfaceCastsSunShadowAddress { get; init; }
    public IReadOnlyList<uint> SurfaceCastsSunShadow { get; set; } = [];
    public uint UsageCount { get; init; }

    internal int[] GetRuntimeSlotByAuthoredIndex()
    {
        int length = Surfaces.Count;
        var map = AuthoredSurfaceIndexByRuntimeSlot;
        if (map.Count == 0) return Enumerable.Range(0, length).ToArray();
        if (length != map.Count)
            throw new InvalidDataException($"The authored-surface mapping has {map.Count} rows for {length} surfaces.");

        var slots = new int[length];
        Array.Fill(slots, -1);
        for (int slot = 0; slot < length; ++slot)
        {
            int index = map[slot];
            if ((uint)index >= (uint)length || slots[index] >= 0)
                throw new InvalidDataException($"The authored-surface mapping has invalid index {index} at runtime slot {slot}.");
            slots[index] = slot;
        }
        return slots;
    }
}
