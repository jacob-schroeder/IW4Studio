using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IW4.Formats.SourceFormat.Image;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.Image;
using IW4.Render.Geometry;
using IW4.Render.Metal;
using IW4.Render.WebGpu;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Compilation;

internal static class MapBspBuildCache
{
    private const long MaximumEntryBytes = 512L * 1024 * 1024;
    private const long MaximumCacheBytes = 2L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions KeyJsonOptions = new() { IncludeFields = true };
    private static readonly ConditionalWeakTable<XModelSource, byte[]> ModelDocumentDigests = new();
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IW4Studio", "map-bsp-cache", "v1");

    internal static string? CreateKey(MapDocument expanded, string assetName,
        IReadOnlyDictionary<string, MaterialSource> materials,
        IReadOnlyDictionary<string, XModelSource> models, CancellationToken cancellationToken,
        string? serializedExpandedMap = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var files = new KeyFiles(hash, cancellationToken);
        AddText(hash, typeof(MapCompiler).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, typeof(GpuRayTraversal).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, typeof(MetalRayTraversal).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, typeof(WebGpuRayTraversal).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, typeof(ImageExchange).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, typeof(GfxImageAsset).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        AddText(hash, assetName);
        files.AddMapText(serializedExpandedMap ?? MapWriter.Serialize(expanded));
        var materialNames = expanded.Brushes.SelectMany(brush => brush.Faces.Select(face => face.Material))
            .Where(name => !SpatialBrushMaterial.IsSpatial(name))
            .Concat(expanded.Terrains.Select(terrain => terrain.Material)).ToHashSet(StringComparer.Ordinal);
        IReadOnlyDictionary<string, WaterMaterialDefinition> authoredWater =
            WaterMaterialAuthoring.ReadDefinitions(expanded.World.Properties);
        foreach (string name in expanded.Entities.Where(entity => entity.ClassName == "misc_model")
                     .Select(entity => entity.Properties.GetValueOrDefault("model"))
                     .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!models.TryGetValue(name, out XModelSource? model)) return null;
            AddText(hash, name);
            var source = model.Document;
            // File-backed exports contain read-only lists; their source files are still hashed below on every build.
            if (model.SourcePath.Length != 0)
                AddBytes(hash, ModelDocumentDigests.GetValue(model, static value =>
                    SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value.Document, KeyJsonOptions))));
            else AddJson(hash, source);
            foreach (var material in source.Materials) materialNames.Add(material.Name);
            if (model.SourcePath.Length != 0 && !files.Add(model.SourcePath)) return null;
            if (model.SourcePath.Length != 0)
            {
                string? root = Directory.GetParent(Path.GetDirectoryName(model.SourcePath)!)?.FullName;
                if (root is null) return null;
                string native = Path.Combine(root, "xmodel_native", name + ".json");
                if (File.Exists(native))
                {
                    using JsonDocument? modelMetadata = files.ReadJson(native);
                    if (modelMetadata is null) return null;
                    if (!modelMetadata.RootElement.TryGetProperty("lods", out JsonElement lods) ||
                        lods.ValueKind != JsonValueKind.Array) return null;
                    foreach (JsonElement lod in lods.EnumerateArray())
                    {
                        if (!lod.TryGetProperty("modelSurfs", out JsonElement reference) ||
                            reference.ValueKind == JsonValueKind.Null) continue;
                        if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not { } surfs)
                            return null;
                        if (!files.Add(Path.Combine(root, "xmodelsurfs_native", surfs + ".json"))) return null;
                    }
                }
            }
        }
        foreach (string name in materialNames.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!materials.TryGetValue(name, out MaterialSource? material))
            {
                if (authoredWater.TryGetValue(name, out WaterMaterialDefinition? definition) &&
                    materials.TryGetValue(definition.SourceMaterial, out material))
                {
                    AddText(hash, name);
                    AddJson(hash, definition);
                    if (!AddMaterial(hash, material, files)) return null;
                    continue;
                }
                // Caulk and clip materials are intrinsic and have no source asset.
                if (CaulkMaterial.IsCaulk(name) || ClipBrushMaterial.IsCollisionOnly(name)) continue;
                return null;
            }
            if (!AddMaterial(hash, material, files)) return null;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool AddMaterial(IncrementalHash hash, MaterialSource material, KeyFiles files)
    {
        AddJson(hash, new
        {
            material.Name, material.IsSky, material.SamplerState, material.TechniqueSet,
            material.ColorTint, material.DetailScale, material.Surface,
            material.GameFlags, material.SurfaceTypeBits, material.WaterColor,
            material.EnvMapParms, material.OceanFoamImagePath, material.Ocean,
            HasWater = material.IsWater
        });
        if (!material.IsSky && !material.IsWater && material.UsesVertexColor &&
            material.ColorTint != Vector3.One && !AddTintTechniques(hash, material, files)) return false;
        if (material.ImagePath.Length != 0 && !files.Add(material.ImagePath)) return false;
        if (material.OceanFoamImagePath.Length != 0 &&
            !files.Add(material.OceanFoamImagePath)) return false;
        foreach (MaterialSource? layer in new[] { material.NormalMap, material.SpecularMap, material.DetailMap })
        {
            if (layer is null) { AddText(hash, "no-layer"); continue; }
            if (!AddMaterial(hash, layer, files)) return false;
        }
        return true;
    }

    private static bool AddTintTechniques(IncrementalHash hash, MaterialSource material, KeyFiles files)
    {
        if (material.SourceDirectory is not { } root) return false;
        string path = Path.Combine(root, "techsets", material.TechniqueSet + ".techset.json");
        try
        {
            using JsonDocument? document = files.ReadJson(path);
            if (document is null) return false;
            if (!document.RootElement.TryGetProperty("techniques", out JsonElement techniques) ||
                techniques.ValueKind != JsonValueKind.Array) return false;
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (JsonElement technique in techniques.EnumerateArray())
            {
                if (technique.ValueKind == JsonValueKind.Null) continue;
                if (technique.ValueKind != JsonValueKind.String || technique.GetString() is not { } name)
                    return false;
                names.Add(name);
            }
            foreach (string name in names)
                if (!files.Add(Path.Combine(root, "techniques", name + ".tech.json"))) return false;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private sealed class KeyFiles(IncrementalHash hash, CancellationToken token) : IDisposable
    {
        private readonly Dictionary<string, byte[]> _digests = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> _jsonContents = new(StringComparer.Ordinal);
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);

        internal void AddMapText(string value)
        {
            if (value.Length < 16 * 1024)
            {
                AddText(hash, value);
                return;
            }
            hash.AppendData(BitConverter.GetBytes(Encoding.UTF8.GetByteCount(value)));
            Encoder encoder = Encoding.UTF8.GetEncoder();
            ReadOnlySpan<char> remaining = value.AsSpan();
            bool complete;
            do
            {
                token.ThrowIfCancellationRequested();
                encoder.Convert(remaining, _buffer, flush: true,
                    out int charactersUsed, out int bytesUsed, out complete);
                hash.AppendData(_buffer.AsSpan(0, bytesUsed));
                remaining = remaining[charactersUsed..];
            } while (!complete);
        }

        internal bool Add(string path)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) return false;
            string fullPath = Path.GetFullPath(path);
            if (!_digests.TryGetValue(fullPath, out byte[]? digest))
            {
                using var contentHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using FileStream stream = File.OpenRead(path);
                int length;
                while ((length = stream.Read(_buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    contentHash.AppendData(_buffer.AsSpan(0, length));
                }
                digest = contentHash.GetHashAndReset();
                _digests.Add(fullPath, digest);
            }
            AddText(hash, fullPath);
            hash.AppendData(digest);
            return true;
        }

        internal JsonDocument? ReadJson(string path)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) return null;
            string fullPath = Path.GetFullPath(path);
            if (!_jsonContents.TryGetValue(fullPath, out byte[]? contents))
            {
                contents = File.ReadAllBytes(path);
                token.ThrowIfCancellationRequested();
                _jsonContents.Add(fullPath, contents);
                _digests[fullPath] = SHA256.HashData(contents);
            }
            AddText(hash, fullPath);
            hash.AppendData(_digests[fullPath]);
            return JsonDocument.Parse(contents);
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);
    }

    private static void AddText(IncrementalHash hash, string value)
    {
        AddBytes(hash, Encoding.UTF8.GetBytes(value));
    }

    private static void AddJson<T>(IncrementalHash hash, T value)
    {
        AddBytes(hash, JsonSerializer.SerializeToUtf8Bytes(value, KeyJsonOptions));
    }

    private static void AddBytes(IncrementalHash hash, byte[] bytes)
    {
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }

    internal static bool TryRestore(string key, string destination, CancellationToken token)
    {
        string entry = Path.Combine(Root, key + ".d3dbsp");
        string digest = Path.Combine(Root, key + ".sha256");
        string temporary = Path.Combine(Path.GetDirectoryName(destination) ?? ".",
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (!File.Exists(entry) || !File.Exists(digest)) return false;
            string expected = File.ReadAllText(digest);
            if (expected.Length != 64) return false;
            if (!string.Equals(expected, CopyAndHash(entry, temporary, token), StringComparison.Ordinal))
                return false;
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static void Store(string key, string source, CancellationToken token)
    {
        try
        {
            long length = new FileInfo(source).Length;
            if (length == 0 || length > MaximumEntryBytes) return;
            Directory.CreateDirectory(Root);
            string entry = Path.Combine(Root, key + ".d3dbsp");
            string digest = Path.Combine(Root, key + ".sha256");
            string temporary = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                string checksum = CopyAndHash(source, temporary, token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, entry, overwrite: true);
                File.WriteAllText(temporary, checksum);
                File.Move(temporary, digest, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            long size = 0;
            foreach (FileInfo file in new DirectoryInfo(Root).GetFiles("*.d3dbsp")
                         .OrderByDescending(file => file.LastWriteTimeUtc))
            {
                size += file.Length;
                if (size <= MaximumCacheBytes) continue;
                file.Delete();
                string oldDigest = Path.ChangeExtension(file.FullName, ".sha256");
                if (File.Exists(oldDigest)) File.Delete(oldDigest);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string CopyAndHash(string source, string destination, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using FileStream input = File.OpenRead(source);
        using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[64 * 1024];
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer.AsSpan(0, count));
            output.Write(buffer, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
