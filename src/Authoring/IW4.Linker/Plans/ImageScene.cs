using IW4.Game.Assets.Image;
using IW4.Game.Pointers;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Linker.Plans;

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
        var a = definition;
        string name = originalSerializedName;
        if (name.StartsWith(','))
        {
            if (imageStreamReferences.Count != 0)
                throw new InvalidDataException("A comma-prefixed GfxImage reference cannot carry imagefile references.");
            bool blank = a.StreamData.All(s => s.Width == 0 && s.Height == 0 && s.LevelSizeAndOffset == 0);
            if (a is not {
                Format: 0, LevelCount: 0, DimensionCount: 0, MultiFaceControl: 0, TextureControl1: 0,
                Width: 0, Height: 0, Depth: 0, SerializedMemoryLocation: GfxImageMemoryLocation.Local,
                MinLodControl: 0, RenderTargetPitch: 0, SerializedPixelsOffset: 0, MapType: MapType.None,
                TextureSemantic: TextureSemantic.TwoDimensional, Category: ImageCategory.Unknown,
                UseSrgbReads: 0, CardMemory: 0, BaseWidth: 0, BaseHeight: 0, BaseDepth: 0,
                BaseLevelCount: 0, Cached: GfxImageCached.No, PayloadPointer.Type: PointerType.Null
            } || a.PayloadBytes.Count != 0 || a.PayloadByteCount != 0 || a.StreamImageIndex is not null ||
                a.StreamEntries.Count != 0 || !blank)
                throw new InvalidDataException("A comma-prefixed GfxImage provider must have a zeroed reference body.");
            return ExternalAssetLinkPlan.Create(key, XAssetType.Image, name, freeze);
        }

        var parts = Snapshot(a.StreamData);
        var sizes = GfxImageStreamData.ValidateProfileAndComputePartByteCounts(parts);
        bool streamed = sizes.Any(n => n != 0);
        var languages = ValidateLanguages(imageStreamReferences, sizes, streamed);
        var pixels = CapturePixels(freeze, a, streamed);
        return new GfxImageLinkPlan(key, name, Header(a, parts), pixels, languages, freeze);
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
        int n = GfxImageStreamData.EntryCount;
        if (source.Count != 0 && source.Count != n)
            throw new InvalidDataException($"GfxImage requires exactly {n} stream records.");
        var result = new GfxImageStreamData[n];
        for (int i = 0; i < n; i++)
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
                int n = sizes[j];
                if (n == 0 ? part.IsEmpty : !part.IsEmpty && part.ByteLength == n)
                    continue;
                throw new InvalidDataException(n == 0
                    ? $"GfxImage stream part {j} is semantically empty but language 0x{mask:X} supplies an imagefile reference."
                    : $"GfxImage stream part {j} requires 0x{n:X} bytes for language 0x{mask:X}.");
            }
            result[i] = lang;
        }
        return Array.AsReadOnly(result);
    }

    static LinkStorageTarget? CapturePixels(LinkAssetFreezeScope scope, GfxImageAsset a, bool streamed)
    {
        var bytes = a.PayloadBytes?.ToArray() ?? throw new InvalidDataException("GfxImage payload bytes cannot be null.");
        int n = bytes.Length;
        if (streamed && n > 0)
            throw new InvalidDataException("A streamed GfxImage cannot also own an inline pixel payload.");
        if (n == 0 && a.PayloadPointer.Raw != 0)
        {
            if (streamed)
                throw new InvalidDataException("A streamed GfxImage cannot retain an inline pixel-presence cell.");
            throw new NotSupportedException("Canonical linking cannot preserve a present zero-byte GfxImage payload without explicit semantic presence.");
        }

        int size = GfxImagePixelLayout.ComputePayloadByteCount(a.FormatEncoding, a.LevelCount,
            a.IsCubemap, a.TextureRemap, a.Width, a.Height, a.Depth);
        if (n == 0) return null;
        if (size < 1)
            throw new NotSupportedException("Canonical linking requires an owned GfxImage layout with a positive, proven payload size.");
        if (size != n)
            throw new InvalidDataException($"GfxImage inline payload is {n} byte(s); its serialized layout requires {size} byte(s).");
        if (a.TextureSemantic != TextureSemantic.WaterMap)
            return scope.FreezeStorage(a.PayloadPointer, bytes, XFileBlockType.PHYSICAL, 128, null, Pixels);

        if (bytes.AsSpan().ContainsAnyExcept((byte)0))
            throw new InvalidDataException("A source-free RUNTIME GfxImage payload can retain only zero-filled semantic bytes.");
        var zero = LinkStorageSymbol.SourceFree(XFileBlockType.RUNTIME, n, 128, LinkMaterializationKind.RuntimeZeroFill);
        return new LinkStorageTarget(LinkStorageView.Whole(zero), true);
    }

    static byte[] Header(GfxImageAsset a, GfxImageStreamData[] parts)
    {
        var b = new LinkTemplateWriter(GfxImageAsset.SerializedSize);
        b.WriteByte(a.Format);
        b.WriteByte(a.LevelCount);
        b.WriteByte((byte)a.DimensionCount);
        b.WriteByte(a.MultiFaceControl);
        b.WriteUInt32(a.TextureControl1);
        b.WriteUInt16(a.Width);
        b.WriteUInt16(a.Height);
        b.WriteUInt16(a.Depth);
        b.WriteByte((byte)a.SerializedMemoryLocation);
        b.WriteByte(a.MinLodControl);
        b.WriteUInt32(a.RenderTargetPitch);
        b.WriteUInt32(a.SerializedPixelsOffset);
        b.WriteByte((byte)a.MapType);
        b.WriteByte((byte)a.TextureSemantic);
        b.WriteByte((byte)a.Category);
        b.WriteByte(a.UseSrgbReads);
        b.WriteUInt32(a.CardMemory);
        b.WriteUInt16(a.BaseWidth);
        b.WriteUInt16(a.BaseHeight);
        b.WriteUInt16(a.BaseDepth);
        b.WriteByte(a.BaseLevelCount);
        b.WriteByte((byte)a.Cached);
        b.Skip(4);
        foreach (var part in parts)
        {
            b.WriteUInt16(part.Width);
            b.WriteUInt16(part.Height);
            b.WriteUInt32(part.LevelSizeAndOffset);
        }
        b.Skip(4);
        return b.Complete();
    }
}
