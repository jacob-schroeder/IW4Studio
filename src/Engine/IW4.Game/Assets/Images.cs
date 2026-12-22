using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Game.Database.Streaming;

namespace IW4.Game.Assets.Image;

public sealed record GfxImageStreamData(ushort Width, ushort Height, uint LevelSizeAndOffset)
{
    public const int SerializedSize = 8, EntryCount = (int)GfxImageStreamPart.Count;
    private const int CountBits = 26;
    public int LevelMarker => (int)(LevelSizeAndOffset >> CountBits);
    public int CumulativeByteCount => (int)(LevelSizeAndOffset % (1u << CountBits));
    public bool HasStreamingData => (LevelSizeAndOffset | Width | Height) != 0;

    public static int[] ValidateProfileAndComputePartByteCounts(IReadOnlyList<GfxImageStreamData> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count != EntryCount)
            throw new InvalidDataException($"A GfxImage stream profile requires exactly {EntryCount} records.");

        int[] lengths = new int[EntryCount];
        int total = 0;
        for (int i = 0; i < entries.Count; ++i)
        {
            var part = entries[i] ?? throw new InvalidDataException($"GfxImage stream record {i} cannot be null.");
            if (!part.HasStreamingData)
                continue;
            if (i > 0 && lengths[i - 1] == 0)
                throw new InvalidDataException($"GfxImage stream record {i} is active after the empty tail began.");
            int end = part.CumulativeByteCount;
            if (end == 0 || part is { Width: 0 } or { Height: 0 })
                throw new InvalidDataException($"Active GfxImage stream record {i} requires nonzero width, height, and cumulative byte count.");
            lengths[i] = end - total;
            if (lengths[i] <= 0)
                throw new InvalidDataException($"GfxImage stream record {i} does not strictly increase the cumulative byte count.");
            total = end;
        }
        return lengths;
    }
}

public sealed class GfxImageAsset : BaseAsset
{
    public const int SerializedSize = 80;
    private readonly GfxImageMemoryLocation location;
    private readonly uint offset;
    private bool inMainMemory;
    private uint? relocated;
    public override XAssetType SerializedAssetType => XAssetType.Image;
    public byte Format { get; init; }
    public GfxImageFormat FormatEncoding => new GfxImageFormat(Format);
    public byte LevelCount { get; init; }
    public GfxImageDimension DimensionCount { get; init; }
    // Preserve the raw cubemap byte even when it falls outside the usual boolean range.
    public byte MultiFaceControl { get; init; }
    public bool IsCubemap => MultiFaceControl is not 0;
    // The low 24 bits also participate in the native image storage key.
    public uint TextureControl1 { get; init; }
    public GfxImageTextureRemap TextureRemap => new GfxImageTextureRemap(TextureControl1);
    public ushort Width { get; init; }  public ushort Height { get; init; }
    public ushort Depth { get; init; }
    // Registration can relocate the pixels. Relinking needs the original memory location and offset.
    public GfxImageMemoryLocation MemoryLocation
    {
        get => inMainMemory ? GfxImageMemoryLocation.Main : SerializedMemoryLocation;
        init => location = value;
    }
    public GfxImageMemoryLocation SerializedMemoryLocation => location;
    public byte MinLodControl { get; init; }
    public uint RenderTargetPitch { get; init; }
    public uint PixelsOffset { get => relocated ?? offset; init => offset = value; }
    public uint SerializedPixelsOffset => offset;
    public MapType MapType { get; init; }
    public TextureSemantic TextureSemantic { get; init; }
    public ImageCategory Category { get; init; }
    // Only bit 0 controls RSX gamma reads. Round trips must keep the entire byte.
    public byte UseSrgbReads { get; init; }
    public bool UsesSrgbReads => (UseSrgbReads & 1) == 1;
    public uint CardMemory { get; init; }
    public ushort BaseWidth { get; init; }  public ushort BaseHeight { get; init; }
    public ushort BaseDepth { get; init; }
    public byte BaseLevelCount { get; init; }
    public GfxImageCached Cached { get; init; }
    // The word at +0x28 signals pixel presence. Four inline stream records precede the name at +0x4C.
    public XPointerReference PayloadPointer { get; init; }  public IReadOnlyList<GfxImageStreamData> StreamData { get; init; } = [];
    public int? StreamImageIndex { get; init; }
    public IReadOnlyList<DbHeaderImageStreamEntry> StreamEntries { get; init; } = [];
    public int PayloadByteCount { get; init; }
    public IReadOnlyList<byte> PayloadBytes { get; init; } = [];
    public XPointer<string> NamePointer { get; init; }  public string? Name { get; init; }
    public override string? SerializedAssetName => Name;

    internal void ApplyNullPayloadRuntimeHeader(uint? pixelsOffset)
    {
        inMainMemory = true;
        relocated = pixelsOffset ?? relocated;
    }
}
