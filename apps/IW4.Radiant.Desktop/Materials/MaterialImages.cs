using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;
using IW4.Render.Textures;
using Vector3 = System.Numerics.Vector3;

namespace IW4.Radiant.Desktop.Materials;

internal static class MaterialImages
{
    internal static unsafe Bitmap Load(MaterialSource material, int maximumDimension)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDimension, 1);
        if (material.IsWater)
            return CreateWaterPreview(material, Math.Min(maximumDimension, 128));
        if (material.UsesBuiltInWhiteImage)
            return CreateWhitePreview();
        if (material.UsesBuiltInToolArtwork)
            return CreateToolPreview(material.Name);
        Bitmap? bitmap = null;
        if (!material.IsSky && material.SourceImage is { } sourceImage)
        {
            try
            {
                var exchange = new ImageExchange();
                if (exchange.ReadSourceVersion(sourceImage.Root, sourceImage.Name) == 2)
                    bitmap = ReadNativeBitmap(exchange, sourceImage.Root, sourceImage.Name);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Image '{sourceImage.Name}' has invalid source metadata.", exception);
            }
        }
        string extension = Path.GetExtension(material.ImagePath);
        if (bitmap is null && (material.IsSky || extension.Equals(".dds", StringComparison.OrdinalIgnoreCase) ||
                               extension.Equals(".iwi", StringComparison.OrdinalIgnoreCase)))
        {
            ImageSourceMipLevel mip = ReadMip(material, maximumDimension,
                material.IsSky ? ImageFileShape.Cube : ImageFileShape.TwoDimensional);
            // A sky thumbnail displays the first cube face (+X).
            using var pixels = mip.RgbaBytes.Pin();
            bitmap = new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)pixels.Pointer,
                new PixelSize(mip.Width, mip.Height), new Vector(96, 96), checked(mip.Width * 4));
        }
        else if (bitmap is null)
        {
            using var stream = File.OpenRead(material.ImagePath);
            bitmap = new Bitmap(stream);
        }
        if (bitmap.PixelSize.Width <= maximumDimension && bitmap.PixelSize.Height <= maximumDimension)
            return bitmap;
        using (bitmap)
        {
            double scale = (double)maximumDimension / Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            return bitmap.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(bitmap.PixelSize.Width * scale)),
                Math.Max(1, (int)(bitmap.PixelSize.Height * scale))), BitmapInterpolationMode.HighQuality);
        }
    }

    private static unsafe Bitmap ReadNativeBitmap(ImageExchange exchange, string root, string name)
    {
        GfxImageAsset image = exchange.Link(root, name, out IReadOnlyList<byte[]> parts);
        if (image.MapType != MapType.TwoDimensional ||
            image.DimensionCount != GfxImageDimension.TwoDimensional ||
            image.IsCubemap || image.Depth != 1)
            throw new NotSupportedException(
                $"Native image '{name}' is {image.MapType}/{image.DimensionCount} " +
                $"(cubemap={image.IsCubemap}, depth={image.Depth}); material previews require a 2D image.");
        if (!GfxImagePreviewDecoder.TryDecodeBestAvailable(image, new NativeImageParts(name, parts),
                out GfxImagePreviewSnapshot? decoded, out string reason) || decoded is null)
            throw new NotSupportedException($"Native image '{name}' cannot be previewed: {reason}");
        byte[] pixels = decoded.GetRgbaBytesCopy();
        RsxTextureSwizzleDecoder.Decode(RsxTextureCommandBuilder.FromImage(image)).ApplyToRgba(pixels);
        fixed (byte* address = pixels)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)address,
                new PixelSize(decoded.Width, decoded.Height), new Vector(96, 96), checked(decoded.Width * 4));
    }

    private static unsafe Bitmap CreateWhitePreview()
    {
        byte[] pixel = [255, 255, 255, 255];
        fixed (byte* address = pixel)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)address,
                new PixelSize(1, 1), new Vector(96, 96), 4);
    }

    private static readonly Dictionary<char, string[]> ToolGlyphs = new()
    {
        ['A'] = ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['B'] = ["11110", "10001", "10001", "11110", "10001", "10001", "11110"],
        ['C'] = ["01111", "10000", "10000", "10000", "10000", "10000", "01111"],
        ['D'] = ["11110", "10001", "10001", "10001", "10001", "10001", "11110"],
        ['E'] = ["11111", "10000", "10000", "11110", "10000", "10000", "11111"],
        ['F'] = ["11111", "10000", "10000", "11110", "10000", "10000", "10000"],
        ['G'] = ["01111", "10000", "10000", "10111", "10001", "10001", "01111"],
        ['H'] = ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['I'] = ["11111", "00100", "00100", "00100", "00100", "00100", "11111"],
        ['J'] = ["00111", "00010", "00010", "00010", "10010", "10010", "01100"],
        ['K'] = ["10001", "10010", "10100", "11000", "10100", "10010", "10001"],
        ['L'] = ["10000", "10000", "10000", "10000", "10000", "10000", "11111"],
        ['M'] = ["10001", "11011", "10101", "10101", "10001", "10001", "10001"],
        ['N'] = ["10001", "11001", "10101", "10011", "10001", "10001", "10001"],
        ['O'] = ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['P'] = ["11110", "10001", "10001", "11110", "10000", "10000", "10000"],
        ['Q'] = ["01110", "10001", "10001", "10001", "10101", "10010", "01101"],
        ['R'] = ["11110", "10001", "10001", "11110", "10100", "10010", "10001"],
        ['S'] = ["01111", "10000", "10000", "01110", "00001", "00001", "11110"],
        ['T'] = ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
        ['U'] = ["10001", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['V'] = ["10001", "10001", "10001", "10001", "10001", "01010", "00100"],
        ['W'] = ["10001", "10001", "10001", "10101", "10101", "10101", "01010"],
        ['X'] = ["10001", "10001", "01010", "00100", "01010", "10001", "10001"],
        ['Y'] = ["10001", "10001", "01010", "00100", "00100", "00100", "00100"],
        ['Z'] = ["11111", "00001", "00010", "00100", "01000", "10000", "11111"],
        ['0'] = ["01110", "10011", "10101", "10101", "10101", "11001", "01110"],
        ['1'] = ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
        ['2'] = ["01110", "10001", "00001", "00010", "00100", "01000", "11111"],
        ['3'] = ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
        ['4'] = ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
        ['5'] = ["11111", "10000", "10000", "11110", "00001", "00001", "11110"],
        ['6'] = ["01111", "10000", "10000", "11110", "10001", "10001", "01110"],
        ['7'] = ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
        ['8'] = ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
        ['9'] = ["01110", "10001", "10001", "01111", "00001", "00001", "11110"]
    };

    private static unsafe Bitmap CreateToolPreview(string name)
    {
        const int size = 128;
        byte[] pixels = new byte[size * size * 4];
        int hash = 17;
        foreach (char letter in name) hash = unchecked(hash * 31 + letter);
        byte red = (byte)(55 + (uint)hash % 75);
        byte green = (byte)(55 + (uint)(hash >> 8) % 75);
        byte blue = (byte)(65 + (uint)(hash >> 16) % 75);
        if (name == ClipBrushMaterial.PlayerClip) (red, green, blue) = (118, 55, 135);
        else if (name == ClipBrushMaterial.WeaponClip) (red, green, blue) = (145, 78, 32);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool stripe = (x + y) % 32 < 3;
            bool border = y % 64 is 0 or 1 or 62 or 63 || x is 0 or 1 or 126 or 127;
            int offset = (y * size + x) * 4;
            pixels[offset] = border ? (byte)220 : stripe ? (byte)Math.Min(red + 20, 255) : red;
            pixels[offset + 1] = border ? (byte)220 : stripe ? (byte)Math.Min(green + 20, 255) : green;
            pixels[offset + 2] = border ? (byte)220 : stripe ? (byte)Math.Min(blue + 20, 255) : blue;
            pixels[offset + 3] = 255;
        }
        string label = MaterialSource.ToolLabel(name);
        if (label == name) label = Path.GetFileName(name).Replace('_', ' ');
        string[] words = label.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        foreach (string word in words)
        {
            if (lines.Count > 0 && lines[^1].Length + word.Length + 1 <= 18)
                lines[^1] += " " + word;
            else
                lines.Add(word.Length <= 18 ? word : word[..18]);
        }
        if (lines.Count > 4) lines = lines.Take(4).ToList();
        int scale = lines.Count <= 2 && lines.All(line => line.Length <= 9) ? 2 : 1;
        int rowHeight = 7 * scale + 4;
        foreach (int band in new[] { 0, 64 })
        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            string line = lines[lineIndex];
            int left = (size - (line.Length * 6 - 1) * scale) / 2;
            int top = band + (64 - lines.Count * rowHeight) / 2 + lineIndex * rowHeight;
            for (int character = 0; character < line.Length; character++)
            {
                if (!ToolGlyphs.TryGetValue(line[character], out string[]? glyph)) continue;
                for (int row = 0; row < 7; row++)
                for (int column = 0; column < 5; column++)
                {
                    if (glyph[row][column] != '1') continue;
                    for (int dy = 0; dy < scale; dy++)
                    for (int dx = 0; dx < scale; dx++)
                    {
                        int x = left + (character * 6 + column) * scale + dx;
                        int y = top + row * scale + dy;
                        if ((uint)x >= size || (uint)y >= size) continue;
                        int offset = (y * size + x) * 4;
                        pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 250;
                    }
                }
            }
        }
        fixed (byte* address = pixels)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)address,
                new PixelSize(size, size), new Vector(96, 96), size * 4);
    }

    private static unsafe Bitmap CreateWaterPreview(MaterialSource material, int size)
    {
        var pixels = new byte[checked(size * size * 4)];
        // A static tint swatch; the camera owns the GPU simulation and reflections.
        Vector3 color = new(MathF.Sqrt(Math.Clamp(material.WaterColor.X, 0, 1)),
            MathF.Sqrt(Math.Clamp(material.WaterColor.Y, 0, 1)),
            MathF.Sqrt(Math.Clamp(material.WaterColor.Z, 0, 1)));
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int offset = (y * size + x) * 4;
            pixels[offset] = (byte)(Math.Clamp(color.X, 0, 1) * 255);
            pixels[offset + 1] = (byte)(Math.Clamp(color.Y, 0, 1) * 255);
            pixels[offset + 2] = (byte)(Math.Clamp(color.Z, 0, 1) * 255);
            pixels[offset + 3] = byte.MaxValue;
        }
        fixed (byte* address = pixels)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)address,
                new PixelSize(size, size), new Vector(96, 96), checked(size * 4));
    }

    internal static ImageSourceMipLevel LoadCube(MaterialSource material, int maximumDimension)
    {
        ImageSourceMipLevel mip = ReadMip(material, maximumDimension, ImageFileShape.Cube);
        if (mip.Width > maximumDimension || mip.Height > maximumDimension)
            throw new NotSupportedException($"Sky material '{material.Name}' has no cubemap mip within the {maximumDimension}-pixel limit.");
        return mip;
    }

    private static ImageSourceMipLevel ReadNativeCube(ImageExchange exchange, string root, string name, int maximumDimension)
    {
        GfxImageAsset image = exchange.Link(root, name, out IReadOnlyList<byte[]> parts);
        var streams = new NativeImageParts(name, parts);
        bool streamed = streams.TryResolveBestPayload(image, out var level, out _);
        if (!CubeTextureDecoder.TryDecode(image, streamed ? level.Payload : image.PayloadBytes,
                streamed ? level.Width : image.Width, streamed ? level.Height : image.Height,
                streamed ? 1 : Math.Max(1, (int)image.LevelCount), out var cube, out string reason))
            throw new InvalidDataException($"Cannot decode sky image '{name}'. {reason}");

        int mip = 0;
        while (mip + 1 < cube.Faces[0].Count && cube.Faces[0][mip].Width > maximumDimension) mip++;
        int edge = cube.Faces[0][mip].Width;
        int faceBytes = checked(edge * edge * 4);
        var pixels = new byte[checked(faceBytes * 6)];
        for (int face = 0; face < 6; face++)
            cube.Faces[face][mip].PixelBytes.CopyTo(pixels, face * faceBytes);
        RsxTextureSwizzleDecoder.Decode(RsxTextureCommandBuilder.FromImage(image)).ApplyToRgba(pixels);
        return new ImageSourceMipLevel(edge, edge, 1, pixels);
    }

    private static ImageSourceMipLevel ReadMip(MaterialSource material, int maximumDimension, ImageFileShape shape)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDimension, 1);
        if (shape == ImageFileShape.Cube && material.SourceImage is { } source)
        {
            try
            {
                var exchange = new ImageExchange();
                if (exchange.ReadSourceVersion(source.Root, source.Name) == 2)
                    return ReadNativeCube(exchange, source.Root, source.Name, maximumDimension);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException($"Sky image '{source.Name}' has invalid source metadata.", exception);
            }
        }
        if (string.IsNullOrWhiteSpace(material.ImagePath))
            throw new FileNotFoundException($"Material '{material.Name}' has no available color-map image.");
        string extension = Path.GetExtension(material.ImagePath);
        if (extension.Equals(".iwi", StringComparison.OrdinalIgnoreCase))
        {
            if (material.IwdPath is { } package)
            {
                using var archive = ZipFile.OpenRead(package);
                var entry = archive.GetEntry(material.ImagePath) ??
                    throw new FileNotFoundException($"Image '{material.ImagePath}' is missing from '{package}'.");
                using var contents = entry.Open();
                return ImageFileReader.ReadIwi6Mip(contents, entry.Length, maximumDimension, shape);
            }
            using var iwi = File.OpenRead(material.ImagePath);
            return ImageFileReader.ReadIwi6Mip(iwi, iwi.Length, maximumDimension, shape);
        }
        if (!extension.Equals(".dds", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Sky material '{material.Name}' requires a DDS or CoD4 IWI cubemap.");
        using var stream = File.OpenRead(material.ImagePath);
        ImageFileDocument image = new ImageExchange().Read(stream, ImageFileFormat.Dds);
        if (image.Shape != shape)
            throw new NotSupportedException($"Image '{Path.GetFileName(material.ImagePath)}' is {image.Shape}; material '{material.Name}' requires {shape}.");
        ImageSourceMipLevel mip = image.MipLevels.FirstOrDefault(level =>
            level.Width <= maximumDimension && level.Height <= maximumDimension);
        if (mip.Width == 0) mip = image.MipLevels[^1];
        if (shape == ImageFileShape.Cube && (mip.Depth != 1 || mip.Width != mip.Height ||
            mip.RgbaBytes.Length != checked(mip.Width * mip.Height * 4 * 6)))
            throw new InvalidDataException($"Sky material '{material.Name}' requires six square RGBA cube faces.");
        return mip;
    }
}
