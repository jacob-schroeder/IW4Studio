using System.Text;

namespace IW4.Formats.SourceFormat;

internal sealed class SourceOutput
{
    private readonly string root;
    private static readonly UTF8Encoding Encoding = new(false);

    public SourceOutput(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        root = Path.GetFullPath(rootDirectory);
        var folder = Directory.CreateDirectory(root);
        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        if (folder.ResolveLinkTarget(true) is not DirectoryInfo target)
            throw new InvalidDataException("The configured source directory link does not resolve to a directory.");
        root = Path.GetFullPath(target.FullName);
    }

    private static string CheckName(string? value, string label) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() != value || value.Any(char.IsControl)
            ? throw new InvalidDataException($"{label} has no valid asset name.") : value;

    internal static string NormalizeReferencedAssetName(string? name, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return CheckName(name?.StartsWith(',') == true ? name[1..] : name, field);
    }

    internal static string NormalizeOwnedAssetName(string? name, string assetType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetType);
        var path = CheckName(name, assetType).Replace('\\', '/');
        if (path.StartsWith(','))
            throw new InvalidDataException($"A comma-prefixed {assetType} reference has no source body to unlink.");
        if (path.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException($"{assetType} asset name '{name}' cannot be mapped to a source-relative path.");
        return path;
    }

    public IReadOnlyList<string> WriteTextBatch(IEnumerable<(string RelativePath, Action<TextWriter> Write)> files)
        => Publish(files, (stream, emit) =>
        {
            using var output = new StreamWriter(stream, Encoding, 1024, true) { NewLine = "\n" };
            emit(output);
        });

    public IReadOnlyList<string> WriteBinaryBatch(IEnumerable<(string RelativePath, Action<Stream> Write)> files)
        => Publish(files, (stream, emit) => emit(stream));

    private sealed record Item(string Path, string Prefix)
    {
        public string Stage => Prefix + ".tmp";
        public string Backup => Prefix + ".bak";
        public bool Replaced, Installed;
    }

    private Item Prepare(string relativePath, HashSet<string> paths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Source output paths must be relative.");
        string path = Path.GetFullPath(Path.Combine(root, relativePath));
        string rel = Path.GetRelativePath(root, path);
        char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
        if (Path.IsPathRooted(rel) || rel.Split(separators, 2)[0] is "." or "..")
            throw new InvalidDataException($"Source output path '{relativePath}' escapes the configured source directory.");
        if (!paths.Add(path))
            throw new InvalidDataException($"Source output path '{relativePath}' occurs more than once in one write batch.");
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException("A source output path has no parent directory.");

        var current = root;
        foreach (string part in Path.GetRelativePath(root, dir).Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!Directory.Exists(current)) Directory.CreateDirectory(current);
            else if (new DirectoryInfo(current).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Source output directory '{current}' is a filesystem link.");
        }
        return new(path, Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}"));
    }

    private IReadOnlyList<string> Publish<T>(IEnumerable<(string RelativePath, Action<T> Write)> files,
        Action<Stream, Action<T>> write)
    {
        ArgumentNullException.ThrowIfNull(files);
        var batch = files.ToArray();
        if (batch.Any(item => item.Write == null))
            throw new ArgumentException("Source output writers cannot contain null.", nameof(files));
        if (batch.Length == 0) return [];
        var names = new HashSet<string>(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var items = Array.ConvertAll(batch, file => Prepare(file.RelativePath, names));
        bool success = false;
        try
        {
            for (int i = 0; i < items.Length; ++i)
            {
                using var file = File.Open(items[i].Stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                write(file, batch[i].Write);
            }
            foreach (var item in items)
            {
                if (File.Exists(item.Path))
                {
                    File.Move(item.Path, item.Backup);
                    item.Replaced = true;
                }
                File.Move(item.Stage, item.Path);
                item.Installed = true;
            }
            success = true;
            return Array.AsReadOnly(Array.ConvertAll(items, item => item.Path));
        }
        catch (Exception cause)
        {
            List<Exception> errors = [cause];
            for (int i = items.Length - 1; i >= 0; --i)
            {
                var item = items[i];
                try
                {
                    if (item.Installed && File.Exists(item.Path)) File.Delete(item.Path);
                    if (item.Replaced && File.Exists(item.Backup)) File.Move(item.Backup, item.Path, true);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1)
                throw new AggregateException("Source output failed and one or more prior files could not be restored.", errors);
            throw;
        }
        finally
        {
            foreach (var item in items)
            {
                Remove(item.Stage);
                if (success) Remove(item.Backup);
            }
        }
    }

    private static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
