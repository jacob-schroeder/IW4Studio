using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IW4.Studio.Documents;

// A directory can contain overlapping package names, including a map and its
// _load zone. Serialize writers and recovery across Studio processes.
internal sealed class SaveRecovery : IDisposable
{
    private readonly string folder;
    private readonly string journalPath;
    private readonly ITransactionalSaveFileSystem storage;
    private readonly Mutex mutex;
    private SaveJournal? active;

    internal bool HasRecord => active != null;

    internal static string DirectoryKey(string folder) =>
        OperatingSystem.IsLinux() ? folder : folder.Normalize().ToUpperInvariant();

    private static string JournalPath(string folder)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(root)) throw new IOException("The per-user application data folder is unavailable.");
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DirectoryKey(folder))));
        // Never take rollback instructions from a map directory supplied by somebody else.
        return Path.Combine(root, "IW4Studio", "SaveRecovery", id + ".pending");
    }

    internal SaveRecovery(string folder, ITransactionalSaveFileSystem storage, CancellationToken token = default)
    {
        this.folder = folder;
        this.storage = storage;
        journalPath = JournalPath(folder);
        mutex = new Mutex(false, "IW4Studio.Save." + Path.GetFileNameWithoutExtension(journalPath));
        try
        {
            // An import can open a package while holding its session lock. Never
            // wait indefinitely for a publisher that may also need that session.
            long started = Environment.TickCount64;
            while (!mutex.WaitOne(250))
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 - started >= 10_000)
                    throw new IOException($"Studio is still using '{folder}'. Retry when the other operation finishes.");
            }
        }
        catch (AbandonedMutexException)
        {
            // The interrupted writer released ownership to this thread.
        }
        catch
        {
            mutex.Dispose();
            throw;
        }

        try { Recover(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        mutex.ReleaseMutex();
        mutex.Dispose();
    }

    internal void Record(SaveJournal journal)
    {
        journal.Validate();
        string root = TransactionalSaveFileSystem.Parent(journalPath);
        Directory.CreateDirectory(root);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
        string temporary = Path.Combine(root, $"{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                file.Write(SHA256.HashData(bytes));
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, journalPath);
            active = journal;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    internal void Retire()
    {
        File.Delete(journalPath);
        active = null;
    }

    internal void Recover()
    {
        if (active is null && !TransactionalSaveFileSystem.ExistsForRecovery(journalPath)) return;
        TransactionalSaveDirectory? staging = null;
        try
        {
            active ??= Read();
            active.Validate();
            staging = new TransactionalSaveDirectory(folder, active.FastFile.Name, active.StageId);
            active.Reconcile(folder, staging, storage, Retire);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException)
        {
            if (staging != null && active is null)
                throw new IOException($"Studio recovered the save but could not finish cleaning up '{staging.Path}'. " +
                    $"Retry opening or saving. {error.Message}", error);
            string locations = staging is null ? $"'{journalPath}'" : $"'{staging.Path}' and '{journalPath}'";
            throw new IOException($"Studio could not recover the interrupted save in '{folder}'. " +
                $"{error.Message} Preserve the recovery files at {locations}.", error);
        }
    }

    private SaveJournal Read()
    {
        using var stream = File.OpenRead(journalPath);
        if (stream.Length is <= SHA256.HashSizeInBytes or > 64 * 1024)
            throw new InvalidDataException("Invalid Save As recovery record size.");
        Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
        stream.ReadExactly(checksum);
        var bytes = new byte[stream.Length - checksum.Length];
        stream.ReadExactly(bytes);
        if (!checksum.SequenceEqual(SHA256.HashData(bytes)))
            throw new InvalidDataException("Damaged Save As recovery record.");
        return JsonSerializer.Deserialize<SaveJournal>(bytes, JsonSerializerOptions.Strict)
            ?? throw new InvalidDataException("Missing Save As recovery record.");
    }
}
