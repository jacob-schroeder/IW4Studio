using IW4.Loaders.Database.Planning;

namespace IW4.Studio.Documents;

// Hold the same directory locks as publication throughout a synchronous load.
// Order by the physical directory key so overlapping dependency plans cannot deadlock.
internal sealed class SaveReadScope : IDisposable
{
    private readonly List<SaveRecovery> locks = [];
    internal string[] AdditionalDirectories { get; }

    internal SaveReadScope(string source, string? dependencyRoot = null)
    {
        var storage = new TransactionalSaveFileSystem();
        var full = Path.GetFullPath(source);
        var sourceDirectory = TransactionalSaveFileSystem.Parent(full);
        var root = dependencyRoot ?? sourceDirectory;
        AdditionalDirectories = dependencyRoot is null
            ? [] : DbZoneCatalog.ResolveAdditionalDependencyDirectories(root).ToArray();
        List<string> directories = [root, .. AdditionalDirectories];
        // A staged candidate can fall back to the destination even when its
        // dependencies come from a different source directory.
        if (sourceDirectory != root)
        {
            directories.Add(sourceDirectory);
            if (Path.GetDirectoryName(sourceDirectory) is { } fallback) directories.Add(fallback);
        }
        if (Path.GetDirectoryName(root) is { } parent) directories.Add(parent);
        if (new FileInfo(full).LinkTarget != null)
            directories.Add(TransactionalSaveFileSystem.Parent(storage.ResolveExistingFilePath(full)));

        var folders = directories.Select(storage.ResolveExistingDirectoryPath)
            .DistinctBy(SaveRecovery.DirectoryKey).OrderBy(SaveRecovery.DirectoryKey, StringComparer.Ordinal);
        try
        {
            foreach (var folder in folders) locks.Add(new SaveRecovery(folder, storage));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var scope in locks) scope.Dispose();
    }
}
