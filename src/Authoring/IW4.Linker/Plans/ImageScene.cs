using IW4.Game.Assets.Image;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

// Reference definitions synthesize a zeroed body. Owned definitions preserve
// null payloads and distinguish inline bytes, RUNTIME pixels and imagefile ranges.
internal sealed class GfxImageLinkPlan : AssetLinkPlan
{
    const int NameOffset = 76;
    const string Pixels = "GfxImage.Pixels";
    internal override LinkStorageSymbol Root { get; }
    internal IReadOnlyList<ImageFileStreamLanguageReferences> StreamReferences { get; }

    public static AssetLinkPlan Freeze(AssetKey key, string originalSerializedName,
        GfxImageAsset definition, IReadOnlyList<ImageFileStreamLanguageReferences> imageStreamReferences,
        LinkAssetFreezeScope freeze)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(imageStreamReferences);
        ArgumentNullException.ThrowIfNull(freeze);
        string name = originalSerializedName;
        if (name.StartsWith(','))
        {
            if (imageStreamReferences.Count != 0)
                throw new InvalidDataException("A comma-prefixed GfxImage reference cannot carry imagefile references.");
            bool blank = definition.StreamData.All(part => part.Width == 0 && part.Height == 0 && part.LevelSizeAndOffset == 0);
            if (definition is not {
                Format: 0, LevelCount: 0, DimensionCount: 0, MultiFaceControl: 0, TextureControl1: 0,
                Width: 0, Height: 0, Depth: 0, SerializedMemoryLocation: GfxImageMemoryLocation.Local,
                MinLodControl: 0, RenderTargetPitch: 0, SerializedPixelsOffset: 0, MapType: MapType.None,
                TextureSemantic: TextureSemantic.TwoDimensional, Category: ImageCategory.Unknown,
                UseSrgbReads: 0, CardMemory: 0, BaseWidth: 0, BaseHeight: 0, BaseDepth: 0,
                BaseLevelCount: 0, Cached: GfxImageCached.No, PayloadPointer.Type: PointerType.Null
            } || definition.PayloadBytes.Count != 0 || definition.PayloadByteCount != 0 || definition.StreamImageIndex is not null ||
                definition.StreamEntries.Count != 0 || !blank)
                throw new InvalidDataException("A comma-prefixed GfxImage provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.Image, name, freeze);
        }

        var parts = Snapshot(definition.StreamData);
        var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(parts);
        bool streamed = sizes.Any(size => size != 0);
        var languages = ValidateLanguages(imageStreamReferences, sizes, streamed);
        var pixels = CapturePixels(freeze, definition, streamed);
        return new GfxImageLinkPlan(key, name, Header(definition, parts), pixels, languages, freeze);
    }

    GfxImageLinkPlan(AssetKey key, string name, byte[] bytes, LinkStorageTarget? pixels,
        IReadOnlyList<ImageFileStreamLanguageReferences> languages, LinkAssetFreezeScope scope)
        : base(key, name, scope.FreezeProviderName(name, NameOffset, "Asset.Name"), false)
    {
        StreamReferences = languages;
        Root = LinkStorageSymbol.SourceBytes(XFileBlockType.TEMP, bytes, 4, Links);
        IEnumerable<LinkOperation> Links(LinkStorageSymbol owner)
        {
            yield return NameOperation(owner, NameOffset);
            if (pixels is { } target)
                yield return new PresenceStorageLinkOperation(new LinkStorageCell(owner, 40), target.View, Pixels);
        }
    }

    static GfxImageStreamData[] Snapshot(IReadOnlyList<GfxImageStreamData> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int partCount = GfxImageStreamData.EntryCount;
        if (source.Count != 0 && source.Count != partCount)
            throw new InvalidDataException($"GfxImage requires exactly {partCount} stream records.");
        var result = new GfxImageStreamData[partCount];
        for (int i = 0; i < partCount; i++)
            result[i] = source.Count == 0 ? new(0, 0, 0)
                : source[i] ?? throw new InvalidDataException("GfxImage stream records cannot contain null.");
        return result;
    }

    static IReadOnlyList<ImageFileStreamLanguageReferences> ValidateLanguages(
        IReadOnlyList<ImageFileStreamLanguageReferences> input, int[] sizes, bool streamed)
    {
        if (input.Count == 0)
        {
            if (streamed)
                throw new InvalidDataException("A streamed GfxImage requires four imagefile references for every language.");
            return Array.Empty<ImageFileStreamLanguageReferences>();
        }
        if (!streamed)
            throw new InvalidDataException("A non-streamed GfxImage cannot carry imagefile references.");

        HashSet<uint> seen = [];
        var result = new ImageFileStreamLanguageReferences[input.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var lang = input[i] ?? throw new InvalidDataException("GfxImage imagefile language references cannot contain null.");
            var mask = lang.LanguageMask;
            if (!seen.Add(mask))
                throw new InvalidDataException($"GfxImage has duplicate stream contributions for language 0x{mask:X}.");
            for (int j = 0; j < sizes.Length; j++)
            {
                var part = lang.References[j];
                int size = sizes[j];
                if (size == 0 ? part.IsEmpty : !part.IsEmpty && part.ByteLength == size)
                    continue;
                throw new InvalidDataException(size == 0
                    ? $"GfxImage stream part {j} is semantically empty but language 0x{mask:X} supplies an imagefile reference."
                    : $"GfxImage stream part {j} requires 0x{size:X} bytes for language 0x{mask:X}.");
            }
            result[i] = lang;
        }
        return Array.AsReadOnly(result);
    }

    static LinkStorageTarget? CapturePixels(LinkAssetFreezeScope scope, GfxImageAsset image, bool streamed)
    {
        var bytes = image.PayloadBytes?.ToArray() ?? throw new InvalidDataException("GfxImage payload bytes cannot be null.");
        int length = bytes.Length;
        if (streamed && length > 0)
            throw new InvalidDataException("A streamed GfxImage cannot also own an inline pixel payload.");
        if (length == 0 && image.PayloadPointer.Raw != 0)
        {
            if (streamed)
                throw new InvalidDataException("A streamed GfxImage cannot retain an inline pixel-presence cell.");
            throw new NotSupportedException("Canonical linking cannot preserve a present zero-byte GfxImage payload without explicit semantic presence.");
        }

        int size = GfxImagePixelLayout.ComputePayloadByteCount(image.FormatEncoding, image.LevelCount,
            image.IsCubemap, image.TextureRemap, image.Width, image.Height, image.Depth);
        if (length == 0) return null;
        if (size < 1)
            throw new NotSupportedException("Canonical linking requires an owned GfxImage layout with a positive, proven payload size.");
        if (size != length)
            throw new InvalidDataException($"GfxImage inline payload is {length} byte(s); its serialized layout requires {size} byte(s).");
        if (image.TextureSemantic != TextureSemantic.WaterMap)
            return scope.FreezeStorage(image.PayloadPointer, bytes, XFileBlockType.PHYSICAL, 128, null, Pixels);

        if (bytes.AsSpan().ContainsAnyExcept((byte)0))
            throw new InvalidDataException("A source-free RUNTIME GfxImage payload can retain only zero-filled semantic bytes.");
        var zero = LinkStorageSymbol.SourceFree(XFileBlockType.RUNTIME, length, 128, LinkMaterializationKind.RuntimeZeroFill);
        return new LinkStorageTarget(LinkStorageView.Whole(zero), true);
    }

    static byte[] Header(GfxImageAsset image, GfxImageStreamData[] parts)
    {
        var writer = new LinkTemplateWriter(GfxImageAsset.SerializedSize);
        writer.WriteByte(image.Format);
        writer.WriteByte(image.LevelCount);
        writer.WriteByte((byte)image.DimensionCount);
        writer.WriteByte(image.MultiFaceControl);
        writer.WriteUInt32(image.TextureControl1);
        writer.WriteUInt16(image.Width);
        writer.WriteUInt16(image.Height);
        writer.WriteUInt16(image.Depth);
        writer.WriteByte((byte)image.SerializedMemoryLocation);
        writer.WriteByte(image.MinLodControl);
        writer.WriteUInt32(image.RenderTargetPitch);
        writer.WriteUInt32(image.SerializedPixelsOffset);
        writer.WriteByte((byte)image.MapType);
        writer.WriteByte((byte)image.TextureSemantic);
        writer.WriteByte((byte)image.Category);
        writer.WriteByte(image.UseSrgbReads);
        writer.WriteUInt32(image.CardMemory);
        writer.WriteUInt16(image.BaseWidth);
        writer.WriteUInt16(image.BaseHeight);
        writer.WriteUInt16(image.BaseDepth);
        writer.WriteByte(image.BaseLevelCount);
        writer.WriteByte((byte)image.Cached);
        writer.Skip(4);
        foreach (var part in parts)
        {
            writer.WriteUInt16(part.Width);
            writer.WriteUInt16(part.Height);
            writer.WriteUInt32(part.LevelSizeAndOffset);
        }
        writer.Skip(4);
        return writer.Complete();
    }
}
