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
    const int IndexLimit = 16 << 20, Limit = int.MaxValue - (1 << 20);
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

    static void Validate(AssetPackageContents data)
    {
        long fastFileLength = data.FastFile.Length;
        Check(fastFileLength > 0 && fastFileLength + (data.ImagePackage?.Length ?? 0) + (data.SoundPackage?.Length ?? 0) <= Limit,
            "native payload is empty or too large.");
        Check(data.SelectedRoots.Count > 0, "has no selected rows.");
        foreach (var root in data.SelectedRoots)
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
        foreach (var member in data.Members)
        {
            Check(member?.WireName != null && Enum.IsDefined(member.Type) && member.Included != member.WireName.StartsWith(','),
                "has an invalid member.");
            Check(seen.Add(Identity(member!.Type, member.WireName)), "repeats one logical member.");
        }
    }

    static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static void Write(Stream destination, AssetPackageContents contents)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(contents);
        if (!destination.CanWrite) throw new ArgumentException("Destination must be writable.", nameof(destination));
        Validate(contents);
        Dictionary<string, byte[]> parts = new() { [FastFileEntryName] = contents.FastFile };
        if (contents.ImagePackage != null) parts.Add(ImagePackageEntryName, contents.ImagePackage);
        if (contents.SoundPackage != null) parts.Add(SoundPackageEntryName, contents.SoundPackage);
        var info = parts.Select(part => new Payload(part.Key, part.Value.Length, Digest(part.Value))).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Inventory(Id, "iw4", "ps3",
            [.. contents.SelectedRoots], [.. contents.Members], info), Json);
        Check(bytes.Length <= IndexLimit, "manifest is too large.");

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, true);
        void Put(string path, byte[] data, CompressionLevel level)
        {
            var file = zip.CreateEntry(path, level);
            file.LastWriteTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var writer = file.Open();
            writer.Write(data);
        }
        Put(Index, bytes, CompressionLevel.Optimal);
        foreach (var pair in parts) Put(pair.Key, pair.Value, CompressionLevel.NoCompression);
    }

    static void CopyLimited(Stream input, MemoryStream buffer, long max, string reason)
    {
        var block = new byte[65536];
        while (true)
        {
            int used = input.Read(block);
            if (used == 0) break;
            Check(buffer.Length + used <= max, reason);
            buffer.Write(block.AsSpan(0, used));
        }
        buffer.Position = 0;
    }

    static byte[] Unpack(ZipArchiveEntry part, long max)
    {
        var reason = $"entry '{part.FullName}' is too large.";
        Check(part.Length >= 0 && part.Length <= max, reason);
        using var reader = part.Open();
        using var storage = new MemoryStream(checked((int)part.Length));
        CopyLimited(reader, storage, max, reason);
        return storage.Length == storage.Capacity ? storage.GetBuffer() : storage.ToArray();
    }

    static bool IsPayload(string path) => path is FastFileEntryName or SoundPackageEntryName or ImagePackageEntryName;

    public static AssetPackageContents Read(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("Source must be readable.", nameof(source));
        const string sizeError = "ZIP is too large.";
        using var copy = source.CanSeek ? null : new MemoryStream();
        if (copy == null) Check(source.Length - source.Position <= Limit, sizeError);
        else CopyLimited(source, copy, Limit, sizeError);

        using var zip = new ZipArchive(copy ?? source, ZipArchiveMode.Read, true);
        HashSet<string> paths = [];
        Check(zip.Entries.Count is >= 2 and <= 4 && zip.Entries.All(entry =>
            (entry.FullName == Index || IsPayload(entry.FullName)) && paths.Add(entry.FullName)),
            "has unexpected or duplicate ZIP entries.");
        var document = zip.GetEntry(Index) ?? throw new InvalidDataException("Asset package has no manifest.");
        Inventory inv;
        try
        {
            inv = JsonSerializer.Deserialize<Inventory>(Unpack(document, IndexLimit), Json)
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
        long remaining = Limit;
        Dictionary<string, byte[]> parts = [];
        foreach (var descriptor in inv.Files)
        {
            Check(IsPayload(descriptor.Name) && descriptor.Length is >= 0 and <= Limit && descriptor.Sha256?.Length == 64,
                "has an invalid native file entry.");
            var payload = zip.GetEntry(descriptor.Name) ?? throw new InvalidDataException($"Asset package is missing '{descriptor.Name}'.");
            var data = Unpack(payload, remaining);
            remaining = checked(remaining - data.Length);
            Check(descriptor.Length == data.Length && StringComparer.OrdinalIgnoreCase.Equals(Digest(data), descriptor.Sha256),
                $"file '{descriptor.Name}' failed its SHA-256 check.");
            parts[descriptor.Name] = data;
        }
        Check(parts.TryGetValue(FastFileEntryName, out var fastFile), "has no native fastfile.");
        var result = new AssetPackageContents(fastFile!, parts.GetValueOrDefault(ImagePackageEntryName),
            parts.GetValueOrDefault(SoundPackageEntryName), inv.SelectedRoots!, inv.Members!);
        try { Validate(result); }
        catch (Exception error) when (error is OverflowException or ArgumentException)
        {
            throw new InvalidDataException("Asset package manifest contains an invalid asset identity.", error);
        }
        return result;
    }
}

public enum AssetPackageStatus { Included, Required, Add, Reuse, Conflict, Blocked }
public enum AssetPackageConflictChoice { KeepExisting, Replace }
public sealed record AssetPackageRow(AssetKey? Key, XAssetType Type, string Name, AssetPackageStatus Status,
    string Detail, IReadOnlyList<string> UsedBy, bool CanReplace = false)
{
    public bool IsMissingDependency { get; internal init; }
}

public sealed class AssetPackageExportPreview
{
    readonly byte[]? content;
    public IReadOnlyList<AssetPackageRow> Rows { get; }

    internal AssetPackageExportPreview(IReadOnlyList<AssetPackageRow> rows, byte[]? bytes) =>
        (Rows, content) = (Array.AsReadOnly(rows.ToArray()), bytes);

    public void WriteTo(string path)
    {
        if (content == null) throw new InvalidOperationException("Resolve the blocked assets before exporting.");
        var final = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(final)!, $".{Guid.NewGuid():N}.iw4pkg.tmp");
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(content);
            File.Move(temp, final, true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class AssetPackageZone : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("IW4Studio-package-");
    internal FastFileWorkspace Workspace { get; }
    internal ZoneLinkRequest Request => Workspace.InitialLinkRequest;
    internal LoadedXZone Zone => Workspace.LoadedZone;

    internal AssetPackageZone(byte[] fastFile, byte[]? imagePackage, byte[]? soundPackage)
    {
        string Place(string name, byte[]? data)
        {
            var target = Path.Join(folder.FullName, name);
            if (data != null) File.WriteAllBytes(target, data);
            return target;
        }
        try
        {
            ArgumentNullException.ThrowIfNull(fastFile, "bytes");
            var zone = Place(FastFileEntryName, fastFile);
            Place(ImagePackageEntryName, imagePackage);
            Place(SoundPackageEntryName, soundPackage);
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
        Workspace.Dispose();
        folder.Delete(true);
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
