using System.Security.Cryptography;

namespace IW4.Studio.Documents;

internal sealed record SaveFileChange(string Name, string? Previous, string Pending)
{
    internal static SaveFileChange Capture(TransactionalSaveFile pending, TransactionalSaveFile? previous) =>
        new(Path.GetFileName(pending.Path), previous?.Digest, pending.Digest);

    internal static string BackupName(string name) => $".{name}.bak";

    internal bool ValidDigests() => IsDigest(Pending) && (Previous == null || IsDigest(Previous));

    private static bool IsDigest(string value) =>
        value is { Length: SHA256.HashSizeInBytes * 2 } && value.All(char.IsAsciiHexDigit);
}
