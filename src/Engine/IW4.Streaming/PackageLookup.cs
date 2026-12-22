using System.Collections.Concurrent;

namespace IW4.Streaming;

internal sealed class StreamPackagePathResolver(string fastFilePath, string packageFilePrefix,
    string packageDescription, string? namedPackageFileName = null)
{
    readonly string directory = Path.GetDirectoryName(Path.GetFullPath(fastFilePath)) ?? Environment.CurrentDirectory;
    readonly ConcurrentDictionary<uint, string> found = new();

    public void Clear() => found.Clear();

    public bool TryResolve(uint fileIndex, out string packagePath, out string reason)
    {
        reason = "";
        if (found.TryGetValue(fileIndex, out var cached))
        {
            packagePath = cached;
            return true;
        }

        string name = fileIndex is uint.MaxValue && namedPackageFileName != null
            ? namedPackageFileName : $"{packageFilePrefix}{fileIndex}.pak";
        string local = Path.Combine(directory, name);
        string? parent = Path.GetDirectoryName(directory);
        string? other = parent == null ? null : Path.Combine(parent, name);
        string? candidate = File.Exists(local) ? local : File.Exists(other) ? other : null;
        if (candidate != null)
        {
            packagePath = found.GetOrAdd(fileIndex, candidate);
            return true;
        }

        packagePath = "";
        reason = other == null ? $"missing {packageDescription} {local}"
            : $"missing {packageDescription}; checked {local} and {other}";
        return false;
    }
}
