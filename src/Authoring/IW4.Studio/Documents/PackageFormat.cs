using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using IW4.Game.Assets;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using IW4.Studio.Documents.AssetReferences;
using static IW4.Studio.Documents.AssetPackageArchive;

namespace IW4.Studio.Documents;

public sealed record AssetPackageRoot(XAssetType Type, string? WireName,
    LinkRootIntent Intent, int? OpaqueHeader = null);
public sealed record AssetPackageMember(XAssetType Type, string WireName, bool Included);

public sealed class AssetPackageContents(byte[] fastFile, byte[]? imagePackage, byte[]? soundPackage,
    IReadOnlyList<AssetPackageRoot> selectedRoots, IReadOnlyList<AssetPackageMember> members)
{
    public byte[] FastFile { get; } = fastFile ?? throw new ArgumentNullException(nameof(fastFile));
    public byte[]? ImagePackage { get; } = imagePackage;
    public byte[]? SoundPackage { get; } = soundPackage;
    public IReadOnlyList<AssetPackageRoot> SelectedRoots { get; } = Snapshot(selectedRoots, nameof(selectedRoots));
    public IReadOnlyList<AssetPackageMember> Members { get; } = Snapshot(members, nameof(members));

    static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> values, string parameter)
    {
        ArgumentNullException.ThrowIfNull(values, parameter);
        return Array.AsReadOnly(values.ToArray());
    }
}

// Bounded ZIP for a native fastfile and optional same-stem sidecars. Native
// stream ranges require consumers to place the entries beside one another.
public static class AssetPackageArchive
{
    public const string FastFileEntryName = "zone.ff", ImagePackageEntryName = "zone.pak",
        SoundPackageEntryName = "zone_snd.pak";
    const string Index = "manifest.json", Id = "iw4-studio-package";
    const int IndexLimit = 16 << 20, Limit = int.MaxValue - (1 << 20), BlockSize = 64 * 1024;
    sealed record Inventory(string Format, string Game, string Platform,
        AssetPackageRoot[] SelectedRoots, AssetPackageMember[] Members, Payload[] Files);
    sealed record Payload(string Name, long Length, string Sha256);

    static readonly JsonSerializerOptions Json = new() {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<XAssetType>(null, false),
            new JsonStringEnumConverter<LinkRootIntent>(null, false) }
    };

    internal static AssetKey Identity(XAssetType type, string name) =>
        AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name);

    static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException("Asset package " + reason);
    }

    static void ValidateMetadata(IReadOnlyList<AssetPackageRoot> selectedRoots,
        IReadOnlyList<AssetPackageMember> members, long fastFileLength, long imageLength, long soundLength)
    {
        Check(fastFileLength > 0 && fastFileLength + imageLength + soundLength <= Limit,
            "native payload is empty or too large.");
        Check(selectedRoots.Count > 0, "has no selected rows.");
        foreach (var root in selectedRoots)
        {
            Check(root != null && Enum.IsDefined(root.Type) && Enum.IsDefined(root.Intent), "has an invalid selected row.");
            if (root!.Intent is LinkRootIntent.External or LinkRootIntent.Owned)
            {
                Check(root.WireName != null && !root.OpaqueHeader.HasValue, "asset row lacks a valid wire name.");
                _ = new LinkRoot("package:validation", root.Type, root.Intent, Identity(root.Type, root.WireName!), root.WireName, null);
            }
            else Check(root.WireName == null && (root.Intent == LinkRootIntent.Null) == !root.OpaqueHeader.HasValue,
                "structural row is malformed.");
        }
        HashSet<AssetKey> seen = [];
        foreach (var member in members)
        {
            Check(member?.WireName != null && Enum.IsDefined(member.Type) && member.Included != member.WireName.StartsWith(','),
                "has an invalid member.");
            Check(seen.Add(Identity(member!.Type, member.WireName)), "repeats one logical member.");
        }
    }

    public static void Write(Stream destination, AssetPackageContents contents)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(contents);
        if (!destination.CanWrite) throw new ArgumentException("Destination must be writable.", nameof(destination));
        Write(destination, contents.FastFile, contents.ImagePackage?.AsMemory(), contents.SoundPackage?.AsMemory(),
            contents.SelectedRoots, contents.Members, CancellationToken.None);
    }

    internal static void Write(Stream destination, ReadOnlyMemory<byte> fastFile,
        ReadOnlyMemory<byte>? images, ReadOnlyMemory<byte>? sounds, IReadOnlyList<AssetPackageRoot> selectedRoots,
        IReadOnlyList<AssetPackageMember> members, CancellationToken token)
    {
        ValidateMetadata(selectedRoots, members, fastFile.Length, images?.Length ?? 0, sounds?.Length ?? 0);
        Dictionary<string, ReadOnlyMemory<byte>> parts = new() { [FastFileEntryName] = fastFile };
        if (images is { } image) parts.Add(ImagePackageEntryName, image);
        if (sounds is { } sound) parts.Add(SoundPackageEntryName, sound);
        var info = parts.Select(part =>
        {
            token.ThrowIfCancellationRequested();
            return new Payload(part.Key, part.Value.Length, Convert.ToHexStringLower(SHA256.HashData(part.Value.Span)));
        }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Inventory(Id, "iw4", "ps3",
            [.. selectedRoots], [.. members], info), Json);
        Check(bytes.Length <= IndexLimit, "manifest is too large.");

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, true);
        void Put(string path, ReadOnlyMemory<byte> data, CompressionLevel level)
        {
            var file = zip.CreateEntry(path, level);
            file.LastWriteTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var writer = file.Open();
            while (!data.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(data.Length, BlockSize);
                writer.Write(data.Span[..count]);
                data = data[count..];
            }
        }
        Put(Index, bytes, CompressionLevel.Optimal);
        foreach (var pair in parts) Put(pair.Key, pair.Value, CompressionLevel.NoCompression);
    }

    internal static FileStream CreateSpool() => new(
        Path.Combine(Path.GetTempPath(), $"IW4Studio-package-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BlockSize, FileOptions.DeleteOnClose);

    internal static long CopyLimited(Stream input, Stream output, long max, string reason, CancellationToken token,
        IncrementalHash? digest = null)
    {
        var block = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            long copied = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int used = input.Read(block, 0, BlockSize);
                if (used == 0) return copied;
                Check(copied <= max - used, reason);
                digest?.AppendData(block, 0, used);
                output.Write(block, 0, used);
                copied += used;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    static byte[] ReadManifest(ZipArchiveEntry part, CancellationToken token)
    {
        const string reason = "manifest size is invalid.";
        Check(part.Length is >= 0 and <= IndexLimit, reason);
        using var reader = part.Open();
        var bytes = new byte[checked((int)part.Length)];
        using var storage = new MemoryStream(bytes, writable: true);
        Check(CopyLimited(reader, storage, bytes.Length, reason, token) == bytes.Length, reason);
        return bytes;
    }

    static bool IsPayload(string path) => path is FastFileEntryName or SoundPackageEntryName or ImagePackageEntryName;

    public static AssetPackageContents Read(Stream source)
    {
        Dictionary<string, byte[]> parts = [];
        var inventory = ReadCore(source, (name, length) =>
        {
            var bytes = new byte[checked((int)length)];
            parts.Add(name, bytes);
            return new MemoryStream(bytes, writable: true);
        }, CancellationToken.None);
        return new AssetPackageContents(parts[FastFileEntryName], parts.GetValueOrDefault(ImagePackageEntryName),
            parts.GetValueOrDefault(SoundPackageEntryName), inventory.SelectedRoots, inventory.Members);
    }

    internal static (IReadOnlyList<AssetPackageRoot> Roots, IReadOnlyList<AssetPackageMember> Members) ReadTo(
        Stream source, DirectoryInfo folder, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var inventory = ReadCore(source,
            (name, _) => new FileStream(Path.Join(folder.FullName, name), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, BlockSize), token);
        return (Array.AsReadOnly(inventory.SelectedRoots), Array.AsReadOnly(inventory.Members));
    }

    static Inventory ReadCore(Stream source, Func<string, long, Stream> openDestination, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("Source must be readable.", nameof(source));
        const string zipSizeError = "ZIP is too large.";
        using var spool = source.CanSeek ? null : CreateSpool();
        if (spool == null) Check(source.Length - source.Position <= Limit, zipSizeError);
        else
        {
            CopyLimited(source, spool, Limit, zipSizeError, token);
            spool.Position = 0;
        }

        using var zip = new ZipArchive(spool ?? source, ZipArchiveMode.Read, true);
        HashSet<string> paths = [];
        Check(zip.Entries.Count is >= 2 and <= 4 && zip.Entries.All(entry =>
            (entry.FullName == Index || IsPayload(entry.FullName)) && paths.Add(entry.FullName)),
            "has unexpected or duplicate ZIP entries.");
        var document = zip.GetEntry(Index) ?? throw new InvalidDataException("Asset package has no manifest.");
        Inventory inv;
        try
        {
            inv = JsonSerializer.Deserialize<Inventory>(ReadManifest(document, token), Json)
                ?? throw new InvalidDataException("Asset package manifest is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Asset package manifest is malformed.", error);
        }
        Check((inv.Format, inv.Game, inv.Platform) == (Id, "iw4", "ps3"), "is not an IW4 PS3 package.");
        Check(inv.Files != null && inv.Members != null && inv.SelectedRoots != null, "manifest omits required fields.");
        paths.Clear();
        Check(inv.Files!.Length + 1 == zip.Entries.Count && inv.Files.All(payload => payload != null && paths.Add(payload.Name)),
            "manifest file inventory is invalid.");
        foreach (var descriptor in inv.Files)
            Check(IsPayload(descriptor.Name) && descriptor.Length is >= 0 and <= Limit && descriptor.Sha256?.Length == 64,
                "has an invalid native file entry.");
        var lengths = inv.Files.ToDictionary(file => file.Name, file => file.Length);
        Check(lengths.ContainsKey(FastFileEntryName), "has no native fastfile.");
        try
        {
            ValidateMetadata(inv.SelectedRoots!, inv.Members!, lengths[FastFileEntryName],
                lengths.GetValueOrDefault(ImagePackageEntryName), lengths.GetValueOrDefault(SoundPackageEntryName));
        }
        catch (Exception error) when (error is OverflowException or ArgumentException)
        {
            throw new InvalidDataException("Asset package manifest contains an invalid asset identity.", error);
        }

        foreach (var descriptor in inv.Files)
        {
            token.ThrowIfCancellationRequested();
            var payload = zip.GetEntry(descriptor.Name) ?? throw new InvalidDataException($"Asset package is missing '{descriptor.Name}'.");
            string sizeError = $"file '{descriptor.Name}' does not match its declared length.";
            Check(payload.Length == descriptor.Length, sizeError);
            using var reader = payload.Open();
            using var destination = openDestination(descriptor.Name, descriptor.Length);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Check(CopyLimited(reader, destination, descriptor.Length, sizeError, token, digest) == descriptor.Length, sizeError);
            Check(StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexStringLower(digest.GetHashAndReset()), descriptor.Sha256),
                $"file '{descriptor.Name}' failed its SHA-256 check.");
        }
        return inv;
    }
}

public enum AssetPackageStatus { Included, Required, Add, Reuse, Conflict, Blocked }
public enum AssetPackageConflictChoice { KeepExisting, Replace }
public sealed record AssetPackageRow(AssetKey? Key, XAssetType Type, string Name, AssetPackageStatus Status,
    string Detail, IReadOnlyList<string> UsedBy, bool CanReplace = false)
{
    public bool IsMissingDependency { get; internal init; }
}

public sealed class AssetPackageExportPreview : IDisposable
{
    readonly FileStream? content;
    public IReadOnlyList<AssetPackageRow> Rows { get; }

    internal AssetPackageExportPreview(IReadOnlyList<AssetPackageRow> rows, FileStream? archive) =>
        (Rows, content) = (Array.AsReadOnly(rows.ToArray()), archive);

    public void WriteTo(string path, CancellationToken token = default)
    {
        if (content == null) throw new InvalidOperationException("Resolve the blocked assets before exporting.");
        token.ThrowIfCancellationRequested();
        var final = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(final)!, $".{Guid.NewGuid():N}.iw4pkg.tmp");
        var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            lock (content)
            {
                content.Position = 0;
                long length = content.Length;
                if (CopyLimited(content, output, length, "preview has changed.", token) != length)
                    throw new InvalidDataException("The asset package preview was truncated.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, final, true);
        }
        finally { File.Delete(temp); }
    }

    public void Dispose() => content?.Dispose();
}

internal sealed class AssetPackageZone : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("IW4Studio-package-");
    internal FastFileWorkspace Workspace { get; }
    internal ZoneLinkRequest Request => Workspace.InitialLinkRequest;
    internal LoadedXZone Zone => Workspace.LoadedZone;

    internal AssetPackageZone(Stream source, CancellationToken token, out IReadOnlyList<AssetPackageRoot> roots,
        out IReadOnlyList<AssetPackageMember> members)
    {
        try
        {
            (roots, members) = ReadTo(source, folder, token);
            token.ThrowIfCancellationRequested();
            Workspace = new FastFileDocumentService().Open(new(Path.Join(folder.FullName, FastFileEntryName), Isolated.Instance));
        }
        catch
        {
            folder.Delete(true);
            throw;
        }
    }

    internal NativeStreamPackageBase Sidecars { get; } = NativeStreamPackageBase.Empty;

    internal AssetPackageZone(ReadOnlyMemory<byte> fastFile, ReadOnlyMemory<byte>? imagePackage,
        ReadOnlyMemory<byte>? soundPackage, NativeStreamPackageBase? prior = null)
    {
        try
        {
            var zone = Path.Join(folder.FullName, FastFileEntryName);
            File.WriteAllBytes(zone, fastFile.Span);
            Sidecars = (prior ?? NativeStreamPackageBase.Empty).WriteTo(folder, imagePackage, soundPackage);
            Workspace = new FastFileDocumentService().Open(new(zone, Isolated.Instance));
        }
        catch
        {
            folder.Delete(true);
            throw;
        }
    }

    public void Dispose()
    {
        try { Workspace.Dispose(); }
        finally { folder.Delete(true); }
    }
}

internal sealed record AssetPackageImportItem(AssetPackageRow Row, LinkRoot? Root, LinkAssetProvider? Provider,
    BaseAsset? Definition, WorkspaceAssetCatalogEntry? Destination, AssetPackageZone SourcePackage);

public sealed class AssetPackageImportPreview : IDisposable
{
    AssetPackageZone[]? zones;
    internal IReadOnlyList<AssetPackageZone> Packages =>
        zones ?? throw new ObjectDisposedException(nameof(AssetPackageImportPreview));
    internal Guid DocumentId { get; }
    internal long Revision { get; }
    internal WorkspaceAssetDependencyIndex Dependencies { get; }
    internal IReadOnlyList<AssetPackageImportItem> Items { get; private set; }
    public IReadOnlyList<AssetPackageRow> Rows { get; private set; }
    internal string? DependencyProfile { get; }
    public bool CanLoadDependencies => DependencyProfile != null && Rows.Any(row => row.IsMissingDependency);
    public IReadOnlyList<AssetPackageRoot> SelectedRoots { get; }

    internal AssetPackageImportPreview(Guid documentId, long revision, AssetPackageZone[] packages,
        IReadOnlyList<AssetPackageImportItem> items, WorkspaceAssetDependencyIndex dependencies,
        string? dependencyProfile, IReadOnlyList<AssetPackageRoot> selectedRoots)
    {
        (DocumentId, Revision, zones) = (documentId, revision, packages);
        (Dependencies, DependencyProfile, SelectedRoots) = (dependencies, dependencyProfile, selectedRoots);
        (Items, Rows) = (items, Display(items));
    }

    static IReadOnlyList<AssetPackageRow> Display(IEnumerable<AssetPackageImportItem> list) =>
        Array.AsReadOnly(list.Select(item => item.Row).ToArray());

    internal void UpdateItems(AssetPackageImportItem[] items) =>
        (Items, Rows) = (Array.AsReadOnly(items), Display(items));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref zones, null) is { } owned)
            foreach (var zone in owned) zone.Dispose();
    }
}
