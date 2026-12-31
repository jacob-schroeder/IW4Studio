using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.TechniqueSet;
using IW4.Linker.Packaging;
using IW4.Render.Textures;
using IW4.Runtime.Assets.Images;
using IW4.Studio.Documents;

namespace IW4.Radiant.Desktop.MapCommands;

internal static class LoadZoneCommand
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int PayloadSize = Width * Height / 2;

    internal static int BuildResident(string zoneName, string imageName, string payloadPath,
        string outputPath, string previewPath, string? stockPath)
    {
        if (!zoneName.EndsWith("_load", StringComparison.Ordinal))
            throw new ArgumentException("The loading zone name must end with _load.", nameof(zoneName));
        ArgumentException.ThrowIfNullOrWhiteSpace(imageName);
        byte[] pixels = File.ReadAllBytes(payloadPath);
        Check(pixels.Length == PayloadSize, "Invalid 1280x720 BC1 payload size.");
        var image = new GfxImageAsset
        {
            Name = imageName,
            Format = (byte)GfxImageBaseFormat.CompressedDxt1 | (byte)GfxImageFormatFlags.Linear,
            LevelCount = 1, BaseLevelCount = 1,
            DimensionCount = GfxImageDimension.TwoDimensional,
            TextureControl1 = 0x0001aae4, RenderTargetPitch = 2560,
            Width = Width, BaseWidth = Width, Height = Height, BaseHeight = Height,
            Depth = 1, BaseDepth = 1, MapType = MapType.TwoDimensional,
            TextureSemantic = TextureSemantic.TwoDimensional, Category = ImageCategory.LoadFromFile,
            CardMemory = (uint)pixels.Length, PayloadByteCount = pixels.Length, PayloadBytes = pixels
        };
        var marker = new RawFileAsset { Name = zoneName, Buffer = [0] };
        byte[] package = Ps3LoadZoneBuilder.Build(zoneName, image, [], marker, imageName);
        using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write))
            output.Write(package);

        GfxImageAsset packed = Read(outputPath, imageName, image, pixels.Length);
        Check(packed.PayloadBytes.SequenceEqual(pixels), "Embedded BC1 bytes differ.");
        if (stockPath is not null)
        {
            string stockZone = Path.GetFileNameWithoutExtension(stockPath);
            Check(stockZone.EndsWith("_load", StringComparison.Ordinal), "Expected a stock _load.ff file.");
            Read(stockPath, "loadscreen_" + stockZone[..^5], image, pixels.Length);
        }
        if (!GfxImagePreviewDecoder.TryDecodeSampledBestAvailable(packed,
                UnavailableGfxImagePayloadResolver.Instance, out var preview, out string reason) || preview is null)
            throw new InvalidDataException(reason);
        Check(!preview.HasTransparency, "Decoded image has transparency.");
        using (var output = new FileStream(previewPath, FileMode.CreateNew, FileAccess.Write))
            output.Write(preview.GetPngBytesCopy());
        return 0;
    }

    private static GfxImageAsset Read(string path, string expectedImageName, GfxImageAsset sourceImage, int payloadSize)
    {
        string zoneName = Path.GetFileNameWithoutExtension(path);
        Check(zoneName.EndsWith("_load", StringComparison.Ordinal), "Expected a _load.ff file.");
        using var workspace = new FastFileDocumentService().Open(
            new FastFileDocumentOpenRequest(Path.GetFullPath(path), Isolated.Instance));
        var local = workspace.LoadedZone.Context.AssetPool.Slots.SelectMany(slot => slot.Providers)
            .Select(provider => provider.Asset).ToArray();
        var marker = local.OfType<RawFileAsset>().Single();
        Check(marker.Name == zoneName && marker.Len == 0 && marker.CompressedLen == 0 && marker.Buffer is [0],
            "Unexpected loading zone marker.");
        var materials = local.OfType<MaterialAsset>().ToDictionary(material =>
            material.Info.Name ?? throw new InvalidDataException("A loading material has no name."));
        Check(materials.Count == Ps3LoadZoneBuilder.OwnedMaterialCount, "Expected three loading materials.");
        Check(materials.Keys.Order(StringComparer.Ordinal).SequenceEqual(
                new[] { "$victorybackdrop", "$defeatbackdrop", "$levelbriefing" }.Order(StringComparer.Ordinal)),
            "Unexpected loading material names.");
        foreach (var (name, drawSurf, imageName, sampler, semantic, stateBits) in new[]
        {
            ("$victorybackdrop", 0x8800180080000000UL, "default", MaterialSamplerState.FilterNearest,
                TextureSemantic.ColorMap, 0x18124812U),
            ("$defeatbackdrop", 0x8800180000000000UL, "default", MaterialSamplerState.FilterNearest,
                TextureSemantic.ColorMap, 0x18124812U),
            ("$levelbriefing", 0x8800180040000000UL, expectedImageName,
                MaterialSamplerState.FilterLinear | MaterialSamplerState.ClampMask,
                TextureSemantic.TwoDimensional, 0x18128812U)
        })
        {
            var material = materials[name];
            var texture = material.Textures.Single();
            Check(material.TechniqueSet?.Name?.TrimStart(',') == "2d" &&
                material.Info.SortKey == (MaterialSortKey)34 && material.Info.DrawSurf == new GfxDrawSurf(drawSurf) &&
                material.StateBits.Single().LoadBits.SequenceEqual(new[] { stateBits, 0xe00e0002U }) &&
                texture.Semantic == semantic && texture.SamplerState == sampler &&
                texture.Image?.Name?.TrimStart(',') == imageName, $"Unexpected material profile for {name}.");
        }
        var image = materials["$levelbriefing"].Textures.Single().Image ??
            throw new InvalidDataException("The level briefing has no image.");
        Check(image.Format == sourceImage.Format && image.TextureControl1 == sourceImage.TextureControl1 &&
            image.Width == sourceImage.Width && image.Height == sourceImage.Height && image.Depth == 1 &&
            image.LevelCount == 1 && image.BaseWidth == sourceImage.BaseWidth &&
            image.BaseHeight == sourceImage.BaseHeight && image.BaseDepth == 1 && image.BaseLevelCount == 1 &&
            image.RenderTargetPitch == sourceImage.RenderTargetPitch && image.DimensionCount == sourceImage.DimensionCount &&
            image.MapType == sourceImage.MapType && image.TextureSemantic == sourceImage.TextureSemantic &&
            image.Category == sourceImage.Category && image.SerializedMemoryLocation == GfxImageMemoryLocation.Local &&
            image.SerializedPixelsOffset == 0 && !image.IsCubemap && image.MinLodControl == 0 &&
            image.StreamData.Count == GfxImageStreamData.EntryCount && image.UseSrgbReads == 0 &&
            image.Cached == GfxImageCached.No && image.CardMemory == sourceImage.CardMemory &&
            image.PayloadByteCount == payloadSize && image.PayloadBytes.Count == payloadSize &&
            !image.StreamData.Any(entry => entry.HasStreamingData),
            $"Unexpected PS3 image profile for {expectedImageName}.");
        Console.WriteLine($"{zoneName}: 3 materials, marker, $levelbriefing -> {image.Name}, " +
            $"{image.Width}x{image.Height}, 0x{image.Format:X2}, {image.LevelCount} mip, " +
            $"{image.PayloadByteCount} resident bytes");
        return image;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
