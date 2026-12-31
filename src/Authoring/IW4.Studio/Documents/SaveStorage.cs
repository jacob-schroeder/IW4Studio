using System.Security.Cryptography;

namespace IW4.Studio.Documents;

public interface ITransactionalSaveFileSystem
{
    string GetFullPath(string path);
    string ResolveExistingDirectoryPath(string path);
    string ResolveExistingFilePath(string path);
    bool DirectoryExists(string path);
    bool FileExists(string path);
    TransactionalSaveDirectory CreateTemporarySiblingDirectory(string destinationPath);
    TransactionalSaveFile WriteTemporaryFile(TransactionalSaveDirectory directory, string fileName, Action<Stream> write);
    TransactionalSaveFile WriteTemporaryCopy(TransactionalSaveDirectory directory, string fileName, string sourcePath);
    void CommitTemporaryFile(TransactionalSaveFile temporaryFile, string destinationPath, bool overwrite);
    void RollbackFile(TransactionalSaveFile file);
    void DeleteTemporaryDirectory(TransactionalSaveDirectory directory);
}

public sealed class TransactionalSaveDirectory
{
    public string Path { get; }
    internal Guid Id { get; }

    internal TransactionalSaveDirectory(string folder, string fastFileName, Guid id)
    {
        Id = id;
        Path = System.IO.Path.Combine(folder, $".{fastFileName}.{id:N}.save");
    }
}

public sealed class TransactionalSaveFile : IDisposable
{
    private FileStream? lease;
    public string Path { get; private set; }
    public long Length { get; }
    public ReadOnlyMemory<byte> ContentSha256 { get; }
    internal string Digest => Convert.ToHexString(ContentSha256.Span);

    internal TransactionalSaveFile(string path, long length, ReadOnlySpan<byte> contentSha256, FileStream stream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (contentSha256.Length != SHA256.HashSizeInBytes)
            throw new ArgumentException($"A file identity requires exactly {SHA256.HashSizeInBytes} SHA-256 bytes.", nameof(contentSha256));
        ArgumentNullException.ThrowIfNull(stream);
        (Path, Length, lease) = (path, length, stream);
        ContentSha256 = contentSha256.ToArray();
    }

    internal void MoveTo(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
    }

    public void Dispose()
    {
        if (lease is not { } open) return;
        open.Dispose();
        lease = null;
    }
}

// Files are created exclusively and held read-only until validation,
// publication or rollback. The destination directory must not be concurrently
// changed by a hostile process under the same user account.
public sealed class TransactionalSaveFileSystem : ITransactionalSaveFileSystem
{
    internal const string Conflict = "Save destination already exists and overwrite was not approved.";
    private const FileShare Sharing = FileShare.Read | FileShare.Delete;
    private const int Buffer = 81920;

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
    public string GetFullPath(string path) => Path.GetFullPath(path);
    public string ResolveExistingFilePath(string path) => Physical(path, true);
    public string ResolveExistingDirectoryPath(string path) => Physical(path, false);

    internal static string Parent(string path) => Path.GetDirectoryName(path)
        ?? throw new InvalidDataException("Save destination has no containing directory.");

    private static string Physical(string path, bool file)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full) ?? throw new InvalidOperationException($"Path '{full}' has no filesystem root.");
        var result = Path.TrimEndingDirectorySeparator(root);
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".")
            return file ? throw new FileNotFoundException("The filesystem root is not a file.", full) : result;

        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; ++i)
        {
            var child = Path.Combine(result, parts[i]);
            bool leaf = file && i + 1 == parts.Length;
            FileSystemInfo item = leaf ? new FileInfo(child) : new DirectoryInfo(child);
            if (!item.Exists)
            {
                if (leaf) throw new FileNotFoundException($"File '{child}' does not exist.", child);
                throw new DirectoryNotFoundException($"Directory '{child}' does not exist.");
            }

            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var dest = item.ResolveLinkTarget(true);
                if (dest?.Exists != true)
                    throw new IOException($"Filesystem link '{item.FullName}' has no existing target.");
                if (leaf ? dest is not FileInfo : dest is not DirectoryInfo)
                    throw new IOException($"Filesystem link '{item.FullName}' does not resolve to a {(leaf ? "file" : "directory")}.");
                item = dest;
            }
            result = Path.TrimEndingDirectorySeparator(item.FullName);
        }
        return result;
    }

    internal static bool Protected(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return leaf.StartsWith("imagefile", StringComparison.OrdinalIgnoreCase)
            && leaf.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
    }

    private static void Guard(string path)
    {
        if (Protected(path))
            throw new InvalidOperationException("Packages named 'imagefile*.pak' are immutable and cannot be mutated by Save As.");
    }

    public TransactionalSaveDirectory CreateTemporarySiblingDirectory(string destinationPath)
    {
        Guard(destinationPath);
        var folder = Parent(destinationPath);
        for (int remaining = 128; remaining > 0; --remaining)
        {
            var stage = new TransactionalSaveDirectory(folder, Path.GetFileName(destinationPath), Guid.NewGuid());
            if (DirectoryExists(stage.Path) || FileExists(stage.Path)) continue;
            Directory.CreateDirectory(stage.Path);
            return stage;
        }
        throw new IOException("Could not create a unique Save As staging directory.");
    }

    public void DeleteTemporaryDirectory(TransactionalSaveDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        Guard(directory.Path);
        Directory.Delete(directory.Path);
    }

    public TransactionalSaveFile WriteTemporaryCopy(TransactionalSaveDirectory directory, string fileName, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        using var input = new FileStream(ResolveExistingFilePath(sourcePath), FileMode.Open, FileAccess.Read,
            Sharing, Buffer, FileOptions.SequentialScan);
        return WriteStaged(directory, fileName, writer =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[Buffer];
            int count;
            while ((count = input.Read(buffer)) > 0)
            {
                hash.AppendData(buffer, 0, count);
                writer.Write(buffer, 0, count);
            }
            return hash.GetHashAndReset();
        });
    }

    public TransactionalSaveFile WriteTemporaryFile(TransactionalSaveDirectory directory, string fileName, Action<Stream> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return WriteStaged(directory, fileName, writer =>
        {
            write(writer);
            // A streamed package patches its size fields after the last frame.
            // Hash the final file through the exclusive handle before releasing it.
            writer.Position = 0;
            return SHA256.HashData(writer);
        });
    }

    private static TransactionalSaveFile WriteStaged(TransactionalSaveDirectory directory, string fileName,
        Func<Stream, byte[]> writeAndHash)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName != Path.GetFileName(fileName))
            throw new ArgumentException("A staged file name cannot contain a directory.", nameof(fileName));
        Guard(fileName);
        var target = Path.Combine(directory.Path, fileName);
        var writer = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, Buffer, FileOptions.SequentialScan);
        FileStream? reader = null;
        try
        {
            byte[] digest;
            long length;
            using (writer)
            {
                digest = writeAndHash(writer);
                length = writer.Length;
                writer.Flush(true);
            }
            reader = new(target, FileMode.Open, FileAccess.Read, Sharing, Buffer, FileOptions.None);
            return new(target, length, digest, reader);
        }
        catch
        {
            try { reader?.Dispose(); File.Delete(target); }
            catch (IOException) { }
            throw;
        }
    }

    // File.Exists also reports false for inaccessible files. Recovery must distinguish
    // an absent destination from one it cannot inspect, and must never follow a link.
    internal static bool ExistsForRecovery(string path, bool directory = false)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new IOException($"Expected a {(directory ? "directory" : "file")} without a link at '{path}'.");
        return true;
    }

    internal static TransactionalSaveFile? OpenForRecovery(string path)
    {
        if (!ExistsForRecovery(path)) return null;
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, Sharing, Buffer, FileOptions.SequentialScan);
        try { return new(path, reader.Length, SHA256.HashData(reader), reader); }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal static TransactionalSaveFile? OpenMatchingPackage(string path, string source)
    {
        using var input = File.OpenRead(source);
        TransactionalSaveFile? existing = null;
        byte[]? digest = null;
        try
        {
            // Compare independent streams concurrently. The destination stays
            // leased and is checked again immediately before publication.
            if (input.Length > Buffer)
                Parallel.Invoke(() => digest = SHA256.HashData(input), () => existing = OpenForRecovery(path));
            else
            {
                digest = SHA256.HashData(input);
                existing = OpenForRecovery(path);
            }
        }
        catch (AggregateException error)
        {
            existing?.Dispose();
            throw new IOException($"Could not compare package '{path}': {error.Message}", error);
        }

        if (existing == null || existing.ContentSha256.Span.SequenceEqual(digest)) return existing;
        existing.Dispose();
        return null;
    }

    internal static void CheckIdentity(TransactionalSaveFile file)
    {
        var path = file.Path;
        var current = new FileInfo(path);
        if (!ExistsForRecovery(path) || current.Length != file.Length)
            throw new IOException($"Operation-created file '{path}' no longer has its owned identity.");
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, Sharing);
        if (!CryptographicOperations.FixedTimeEquals(file.ContentSha256.Span, SHA256.HashData(input)))
            throw new IOException($"Operation-created file '{path}' was replaced after creation.");
    }

    public void RollbackFile(TransactionalSaveFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        Guard(file.Path);
        using (file)
        {
            CheckIdentity(file);
            File.Delete(file.Path);
        }
    }

    public void CommitTemporaryFile(TransactionalSaveFile temporaryFile, string destinationPath, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(temporaryFile);
        Guard(temporaryFile.Path);
        Guard(destinationPath);
        CheckIdentity(temporaryFile);
        if (FileExists(destinationPath) && !overwrite) throw new IOException(Conflict);
        File.Move(temporaryFile.Path, destinationPath, overwrite);
        temporaryFile.MoveTo(destinationPath);
    }
}
