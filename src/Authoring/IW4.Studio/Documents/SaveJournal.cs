namespace IW4.Studio.Documents;

// The candidate is renamed last. Its location distinguishes the two sides of
// the commit even if the new fastfile has exactly the same bytes as the old one.
internal sealed record SaveJournal(Guid StageId, SaveFileChange FastFile, SaveFileChange[] Packages)
{
    internal void Reconcile(string folder, TransactionalSaveDirectory staging,
        ITransactionalSaveFileSystem storage, Action retire)
    {
        if (!TransactionalSaveFileSystem.ExistsForRecovery(staging.Path, directory: true))
            throw new DirectoryNotFoundException($"Missing Save As staging directory '{staging.Path}'.");

        var opened = new List<TransactionalSaveFile>();
        var rollback = new List<Action>();
        var leftovers = new List<TransactionalSaveFile>();
        try
        {
            var candidate = Open(staging.Path, FastFile.Name);
            var destination = Open(folder, FastFile.Name);
            bool committed = candidate is null ||
                (FastFile.Pending != FastFile.Previous && destination?.Digest == FastFile.Pending);
            Require(destination, committed ? FastFile.Pending : FastFile.Previous, Path.Combine(folder, FastFile.Name));
            if (candidate != null)
            {
                Require(candidate, FastFile.Pending, candidate.Path);
                leftovers.Add(candidate);
            }

            // Validate the entire set before the first repair. A second interruption
            // can leave some packages already restored and their backups consumed.
            foreach (var package in Packages)
            {
                var path = Path.Combine(folder, package.Name);
                var current = Open(folder, package.Name);
                var pending = Open(staging.Path, package.Name);
                var backup = Open(staging.Path, SaveFileChange.BackupName(package.Name));
                if (pending != null)
                {
                    Require(pending, package.Pending, pending.Path);
                    leftovers.Add(pending);
                }
                if (backup != null) Require(backup, package.Previous, backup.Path);

                if (committed || current?.Digest == package.Previous)
                {
                    if (committed) Require(current, package.Pending, path);
                    if (backup != null) leftovers.Add(backup);
                    continue;
                }

                // A candidate still in staging was never installed by this save.
                if (pending != null || current is null) throw Changed(path);
                Require(current, package.Pending, path);
                Require(backup, package.Previous, Path.Combine(staging.Path, SaveFileChange.BackupName(package.Name)));
                if (backup is null)
                    rollback.Add(() => storage.RollbackFile(current));
                else
                    rollback.Add(() =>
                    {
                        TransactionalSaveFileSystem.CheckIdentity(current);
                        storage.CommitTemporaryFile(backup, path, overwrite: true);
                    });
            }

            foreach (var restore in rollback) restore();
            // Keep the candidate and journal until the set is consistent. Once the
            // journal is gone no later open can replay this rollback.
            retire();
            foreach (var file in leftovers) storage.RollbackFile(file);
        }
        finally
        {
            foreach (var file in opened) file.Dispose();
        }
        storage.DeleteTemporaryDirectory(staging);

        TransactionalSaveFile? Open(string directory, string name)
        {
            var file = TransactionalSaveFileSystem.OpenForRecovery(Path.Combine(directory, name));
            if (file != null) opened.Add(file);
            return file;
        }
    }

    private static void Require(TransactionalSaveFile? file, string? digest, string path)
    {
        if (file?.Digest != digest) throw Changed(path);
    }

    private static IOException Changed(string path) =>
        new($"'{path}' is missing or has changed since Save As. Check the files before retrying.");

    internal void Validate()
    {
        if (StageId == Guid.Empty || FastFile is null || !FastFile.ValidDigests() || string.IsNullOrWhiteSpace(FastFile.Name) ||
            FastFile.Name is "." or ".." || Path.GetFileName(FastFile.Name) != FastFile.Name ||
            TransactionalSaveFileSystem.Protected(FastFile.Name) || Packages is not { Length: 1 or 2 })
            throw new InvalidDataException("Invalid Save As recovery record.");

        string image = NativeStreamPackageBuilder.ImageName(FastFile.Name);
        string sound = NativeStreamPackageBuilder.SoundName(FastFile.Name);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FastFile.Name };
        foreach (var package in Packages)
            if (package is null || !package.ValidDigests() || package.Pending == package.Previous ||
                (package.Name != image && package.Name != sound) ||
                TransactionalSaveFileSystem.Protected(package.Name) || !names.Add(package.Name))
                throw new InvalidDataException("Invalid Save As package record.");
    }
}
