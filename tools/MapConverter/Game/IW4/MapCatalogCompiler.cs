using System.Buffers.Binary;
using System.Text.Json;
using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Localize;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;

namespace MapConverter.Game.IW4;

internal static class MapCatalogCompiler
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private sealed record Map(string MapName, string Title, string Description, string? Sidecar, string? Preview);

    internal static void Build(string manifestPath, string outputPath)
    {
        using var manifest = File.OpenRead(manifestPath);
        var maps = JsonSerializer.Deserialize<Map[]>(manifest, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing catalog maps.");
        var previews = new List<(string Name, GfxImageAsset Image)>();
        var strings = new List<LocalizeAsset>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long residentBytes = 0;
        foreach (Map map in maps.OrderBy(map => map.MapName, StringComparer.Ordinal))
        {
            string id = map.MapName;
            if (id is not { Length: >= 4 and <= 31 } || !id.StartsWith("mp_", StringComparison.Ordinal) ||
                id.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')) || !ids.Add(id))
                throw new InvalidDataException($"Invalid or duplicate engine map name '{id}'.");
            if (string.IsNullOrWhiteSpace(map.Title) || string.IsNullOrWhiteSpace(map.Description) ||
                map.Title.Contains('\0') || map.Description.Contains('\0'))
                throw new InvalidDataException($"Missing or invalid menu text for {id}.");

            string name = "preview_" + id;
            GfxImageAsset? image = null;
            string factions = "us/russia";
            if (map.Sidecar is not null)
            {
                using var session = new DbLoadSession();
                var zone = session.DB_LoadXZone(map.Sidecar, captureZoneObject: false);
                foreach (var slot in zone.Context.AssetPool.Slots)
                {
                    if (map.Preview is null && slot.CanonicalAsset is GfxImageAsset candidate && candidate.Name == name &&
                        Ps3MapUiZoneBuilder.IsResidentPreview(candidate))
                        image = candidate;
                    if (slot.CanonicalAsset is LocalizeAsset text && text.Name == id + "_factions" && !string.IsNullOrEmpty(text.Value))
                        factions = text.Value;
                }
            }
            if (map.Preview is not null) image = ReadCatalogPreview(name, map.Preview);
            if (image is null) continue; // A sidecar without resident art still uses the client's local fallback.
            residentBytes += image.PayloadByteCount;
            if (residentBytes > MaxBytes) throw new InvalidDataException("Catalog previews exceed the 32 MiB resident image budget.");
            previews.Add((name, image));
            strings.Add(new LocalizeAsset { Name = id, Value = map.Title });
            strings.Add(new LocalizeAsset { Name = id + "_desc", Value = map.Description });
            strings.Add(new LocalizeAsset { Name = id + "_factions", Value = factions });
        }

        byte[] bytes = Ps3MapUiZoneBuilder.Build(previews, strings);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Catalog fastfile exceeds the 32 MiB download limit.");
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    private static GfxImageAsset ReadCatalogPreview(string name, string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[18];
        input.ReadExactly(header);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        // The forum writes a 32-bit, uncompressed, top-left-origin TGA with eight alpha bits.
        if (header[0] != 0 || header[1] != 0 || header[2] != 2 || header[16] != 32 || header[17] != 0x28 ||
            width is < 1 or > 512 || height is < 1 or > 288 || input.Length != 18 + width * height * 4)
            throw new InvalidDataException($"Invalid published catalog preview for {name}.");
        byte[] rgba = new byte[width * height * 4];
        input.ReadExactly(rgba);
        for (int index = 0; index < rgba.Length; index += 4)
            (rgba[index], rgba[index + 2]) = (rgba[index + 2], rgba[index]);
        return ImageSourceCompiler.Compile(name, ImageFileDocument.FromRgba(width, height, rgba),
            TextureSemantic.TwoDimensional, usesSrgbReads: false);
    }
}
