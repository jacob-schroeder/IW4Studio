using static IW4.Studio.Documents.AssetPackageArchive;

namespace IW4.Studio.Documents;

// Paths belong to the session's initial snapshot or to a retained package zone.
// Never append in place. A concurrent save can still be reading the previous revision.
internal sealed record NativeStreamPackageBase(string? ImagePath, string? SoundPath)
{
    internal static NativeStreamPackageBase Empty { get; } = new(null, null);
    internal int? ImageLength => ImagePath is null ? null : checked((int)new FileInfo(ImagePath).Length);
    internal int? SoundLength => SoundPath is null ? null : checked((int)new FileInfo(SoundPath).Length);

    internal static NativeStreamPackageBase Capture(string source, out DirectoryInfo? snapshot)
    {
        var full = Path.GetFullPath(source);
        using var access = new SaveReadScope(full);
        string folder = TransactionalSaveFileSystem.Parent(full);
        string? parent = Path.GetDirectoryName(folder);

        string? Find(string name)
        {
            string local = Path.Combine(folder, name);
            if (File.Exists(local)) return local;
            if (parent == null) return null;
            string fallback = Path.Combine(parent, name);
            return File.Exists(fallback) ? fallback : null;
        }

        string? image = Find(NativeStreamPackageBuilder.ImageName(full));
        string? sound = Find(NativeStreamPackageBuilder.SoundName(full));
        snapshot = null;
        if (image == null && sound == null) return Empty;

        var directory = Directory.CreateTempSubdirectory("IW4Studio-streams-");
        try
        {
            var files = new NativeStreamPackageBase(image, sound).WriteTo(directory, null, null);
            snapshot = directory;
            return files;
        }
        catch
        {
            directory.Delete(true);
            throw;
        }
    }

    internal NativeStreamPackageBase WriteTo(DirectoryInfo directory, ReadOnlyMemory<byte>? images, ReadOnlyMemory<byte>? sounds)
    {
        string? Place(string name, string? prior, ReadOnlyMemory<byte>? addition)
        {
            if (prior == null && addition == null) return null;
            var path = Path.Combine(directory.FullName, name);
            using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (prior != null)
            {
                using var input = File.OpenRead(prior);
                input.CopyTo(output);
                if (addition.HasValue && name == SoundPackageEntryName)
                    output.Position = NativeStreamPackageBuilder.SoundStart(checked((int)output.Position));
            }
            if (addition is { } bytes) output.Write(bytes.Span);
            return path;
        }

        return new(Place(ImagePackageEntryName, ImagePath, images),
            Place(SoundPackageEntryName, SoundPath, sounds));
    }
}
