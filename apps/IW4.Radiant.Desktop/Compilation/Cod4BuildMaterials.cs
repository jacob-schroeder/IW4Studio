using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;
using IW4.Linker.D3dbsp;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Compilation;

internal static class Cod4BuildMaterials
{
    private sealed record ImageInput(string SourceName, string Name, TextureSemantic Semantic, bool Srgb, byte[] Bytes);

    internal static IReadOnlyDictionary<string, MaterialSource> Prepare(
        IReadOnlyDictionary<string, MaterialSource> materials, CancellationToken token,
        Dictionary<string, string>? sourceRoots = null)
    {
        if (!materials.Values.Any(material => material.Cod4SourcePath is not null)) return materials;
        var result = new Dictionary<string, MaterialSource>(materials, StringComparer.Ordinal);
        var converter = new Cod4MaterialConversion();
        var resolvers = new Dictionary<string, Func<string, (string ImagePath, string? IwdPath)?>>(StringComparer.Ordinal);
        var converted = new Dictionary<string, MaterialSource>(StringComparer.Ordinal);
        foreach (var (authoredName, source) in materials)
        {
            token.ThrowIfCancellationRequested();
            if (source.Cod4SourcePath is not { } path || source.SourceDirectory is not { } root) continue;
            if (!converted.TryGetValue(path, out var material))
            {
                try
                {
                    if (!resolvers.TryGetValue(root, out var resolve))
                        resolvers.Add(root, resolve = MaterialCatalog.CreatePcImageResolver(root));
                    // Re-read the game definition and its current IWD/loose image bindings on every build.
                    var game = PcMaterialReader.Read(path, source.Name, resolve);
                    material = ConvertMaterial(game, converter, sourceRoots, token);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    NotSupportedException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    material = source with { CatalogIssue = $"Cannot convert CoD4 material '{source.Name}': {error.Message}" };
                }
                converted.Add(path, material);
            }
            result[authoredName] = material;
        }
        return result;
    }

    private static MaterialSource ConvertMaterial(MaterialSource source, Cod4MaterialConversion converter,
        Dictionary<string, string>? sourceRoots, CancellationToken token)
    {
        string name = D3dbspAssetLinker.GetWorldMaterialName(source.Name);
        var inputs = new List<ImageInput>();
        byte[] json = converter.CreateMaterial(source, name, (imageName, semantic, srgb, binding) =>
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes = ReadImage(binding);
            // Content-addressed references prevent two SDK libraries or roles from giving
            // the linker different images under the same native name.
            string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            string target = $"cod4/{(byte)semantic}{(srgb ? "s" : "l")}/{digest[..24]}";
            inputs.Add(new(imageName, target, semantic, srgb, bytes));
            return target;
        });
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(name));
        hash.AppendData([0]);
        hash.AppendData(json);
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IW4Studio", "cod4-material-cache", "v1");
        string entry = Path.Combine(cache, Convert.ToHexStringLower(hash.GetHashAndReset()));
        string materialFile = $"materials/{name}.json";
        if (!Directory.Exists(entry))
        {
            Directory.CreateDirectory(cache);
            string staging = Path.Combine(cache, Guid.NewGuid().ToString("N") + ".building");
            Directory.CreateDirectory(staging);
            try
            {
                var exchange = new ImageExchange();
                foreach (var input in inputs)
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = new MemoryStream(input.Bytes, writable: false);
                    try { exchange.ImportIwi6Native(staging, input.Name, stream, input.Semantic, input.Srgb); }
                    catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException)
                    {
                        throw new InvalidDataException($"Cannot convert {input.Semantic} image '{input.SourceName}': {error.Message}", error);
                    }
                }
                string path = Path.Combine(staging, materialFile);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, json);
                token.ThrowIfCancellationRequested();
                try { Directory.Move(staging, entry); }
                catch (IOException) when (Directory.Exists(entry)) { /* Another build published this content. */ }
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        }
        var result = MaterialCatalog.ReadOne(entry, name) ??
            throw new InvalidDataException($"The converted material '{name}' is missing its color image.");
        if (sourceRoots is not null)
            sourceRoots[$"techsets/{result.TechniqueSet}.techset.json"] = Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3");
        return result;
    }

    private static byte[] ReadImage(MaterialSource binding)
    {
        const int maxLength = 256 * 1024 * 1024;
        if (binding.IwdPath is null)
        {
            using var stream = File.OpenRead(binding.ImagePath);
            return Read(stream, stream.Length);
        }
        using var archive = ZipFile.OpenRead(binding.IwdPath);
        var entry = archive.GetEntry(binding.ImagePath) ??
            throw new FileNotFoundException($"Missing image '{binding.ImagePath}' in '{binding.IwdPath}'.");
        using var content = entry.Open();
        return Read(content, entry.Length);

        byte[] Read(Stream stream, long length)
        {
            if (length > maxLength) throw new NotSupportedException($"Image '{binding.ImagePath}' exceeds the 256 MiB import limit.");
            var bytes = new byte[checked((int)length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
