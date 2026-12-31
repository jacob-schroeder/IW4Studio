using System.Security.Cryptography;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;
using IW4.Studio.Documents.Memory;

namespace IW4.Studio.Documents;

public enum SaveAsStage { Linking, Packaging, WritingTemporary, VerifyingCandidate, Committing }
public sealed record SaveAsProgress(SaveAsStage Stage, string Message);

// Lets callers inspect a flushed candidate before publication.
public interface ITransactionalSaveCandidateValidator
{
    IReadOnlyList<string> Validate(string candidatePath, CancellationToken cancellationToken = default);
}

public sealed record SaveAsRequest(string DestinationPath, bool AllowOverwrite,
    ITransactionalSaveCandidateValidator? CandidateValidator = null, bool FastCompression = false);

public sealed class SaveAsResult
{
    public bool Succeeded { get; }
    public bool Cancelled { get; }
    public string? DestinationPath { get; }
    public IReadOnlyList<string> Diagnostics { get; }

    internal SaveAsResult(bool succeeded, bool cancelled, string? destinationPath, IEnumerable<string> diagnostics)
    {
        (Succeeded, Cancelled, DestinationPath) = (succeeded, cancelled, destinationPath);
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }
}

// Publishes one immutable revision of the fastfile and its sidecars
// through a staged, rollback-capable filesystem transaction.
public sealed class TransactionalSaveAsService
{
    private readonly ITransactionalSaveFileSystem storage;
    private readonly ZoneLinker linker;
    private readonly FastFilePackager pack;

    public TransactionalSaveAsService(ZoneLinker? zoneLinker = null, FastFilePackager? packager = null,
        ITransactionalSaveFileSystem? fileSystem = null)
    {
        storage = fileSystem ?? new TransactionalSaveFileSystem();
        linker = zoneLinker ?? new();
        pack = packager ?? new();
    }

    internal static bool IsProtectedImageFilePackagePath(string path) => TransactionalSaveFileSystem.Protected(path);

    public bool TargetsOpenFastFile(FastFileWorkspace workspace, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.IsBlank) return false;
        string source = storage.GetFullPath(workspace.SourcePath);
        string target = storage.GetFullPath(destinationPath);
        // Extraction must protect the input even on case-insensitive volumes.
        StringComparison comparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return SameFile(storage, source, target, comparison);
    }

    private static bool SameFile(ITransactionalSaveFileSystem fs, string source, string target,
        StringComparison comparison)
    {
        if (string.Equals(source, target, comparison)) return true;
        if (!fs.FileExists(source)) return false;
        string physical = fs.ResolveExistingFilePath(source);
        return string.Equals(physical, target, comparison) ||
            fs.FileExists(target) && string.Equals(fs.ResolveExistingFilePath(target), physical, comparison);
    }

    public SaveAsResult SaveAs(FastFileEditingSession session, SaveAsRequest request,
        IProgress<SaveAsProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationPath);
        ArgumentNullException.ThrowIfNull(session);
        session.ThrowIfDisposed();
        return new Publication(storage, request, session, progress, cancellationToken).Run(linker, pack);
    }

    private static string Explain(Exception error) => $"{error.GetType().Name}: {error.Message}";

    private sealed class Sidecar(string kind, string path, TransactionalSaveFile file)
    {
        public readonly string Kind = kind, Path = path;
        public readonly TransactionalSaveFile Pending = file;
        public TransactionalSaveFile? Previous;
    }

    private sealed class Publication(ITransactionalSaveFileSystem fs, SaveAsRequest request,
        FastFileEditingSession session, IProgress<SaveAsProgress>? progress, CancellationToken token)
    {
        private readonly List<string> messages = [];
        private readonly List<Sidecar> sidecars = [];
        private readonly List<TransactionalSaveFile> unchangedPackages = [];
        private FastFileFrameIndex? savedFrames;
        private TransactionalSaveDirectory? staging;
        private TransactionalSaveFile? candidate;
        private SaveRecovery? recovery;
        private bool committed;

        public SaveAsResult Run(ZoneLinker linker, FastFilePackager packager)
        {
            bool cancelled = false;
            string? path = null;
            try
            {
                token.ThrowIfCancellationRequested();
                path = Save(linker, packager, Destination());
            }
            catch (OperationCanceledException)
            {
                messages.Add("Save As was cancelled before commit.");
                cancelled = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or InvalidOperationException or NotSupportedException or ArgumentException or KeyNotFoundException or OverflowException)
            {
                messages.Add(Explain(error));
            }
            finally
            {
                using (recovery) CleanUpStaging();
            }
            return new(path != null, cancelled, path, messages);
        }

        private void CleanUpStaging()
        {
            foreach (var package in unchangedPackages) package.Dispose();
            // Once recorded, only recovery may roll back the set. A failed move
            // may already have changed the destination even if the caller saw an error.
            bool recover = recovery is { HasRecord: true } && !committed;
            bool discardCandidates = !committed && !recover;
            if (candidate != null) Finish(candidate, "fastfile", discardCandidates);
            foreach (var item in sidecars)
            {
                Finish(item.Pending, item.Kind + " package", discardCandidates);
                if (item.Previous != null) Finish(item.Previous, item.Kind + " package backup", discard: !recover);
            }
            if (recovery is { HasRecord: true })
            {
                if (recover)
                {
                    Cleanup(recovery.Recover, "Could not finish Save As rollback");
                    return;
                }
                if (!Cleanup(recovery.Retire, "Could not remove the Save As recovery record")) return;
            }
            if (staging != null)
                Cleanup(() => fs.DeleteTemporaryDirectory(staging),
                    $"Could not remove Save As staging directory '{staging.Path}'");
        }

        private string Destination()
        {
            var path = fs.GetFullPath(request.DestinationPath);
            if (IsProtectedImageFilePackagePath(path))
                throw new InvalidOperationException("Save As cannot target an immutable imagefile*.pak package.");
            var parent = TransactionalSaveFileSystem.Parent(path);
            if (!fs.DirectoryExists(parent))
                throw new DirectoryNotFoundException($"Save destination directory '{parent}' does not exist.");
            path = Path.Combine(fs.ResolveExistingDirectoryPath(parent), Path.GetFileName(path));
            if (!session.Workspace.IsBlank && session.Workspace.SourcePath is { } source &&
                fs.FileExists(source) && SameFile(fs, fs.GetFullPath(source), path, StringComparison.Ordinal))
                path = fs.ResolveExistingFilePath(source);
            // Repair an interrupted destination before even the candidate validator
            // can read its packages. Reacquire after linking to protect installation.
            using var access = OpenDestination(path);
            return path;
        }

        private SaveRecovery OpenDestination(string path)
        {
            var access = new SaveRecovery(TransactionalSaveFileSystem.Parent(path), fs, token);
            try
            {
                if (fs.FileExists(path) && !request.AllowOverwrite)
                    throw new IOException(TransactionalSaveFileSystem.Conflict);
                return access;
            }
            catch
            {
                access.Dispose();
                throw;
            }
        }

        private void Report(SaveAsStage stage, string message)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(stage, message));
        }

        private TransactionalSaveFile? WriteLinked(ZoneLinker linker, FastFilePackager packager,
            FastFileSaveRevision revision, DbHeaderAuthoringMetadata header, SavedFastFile? saved,
            TransactionalSaveDirectory directory, string name)
        {
            Report(SaveAsStage.Linking, $"Preparing linked revision {revision.Revision}.");
            var link = session.LinkForSave(revision, linker);
            messages.AddRange(link.Errors);
            if (!link.Succeeded) return null;

            Report(SaveAsStage.Packaging, "Streaming the linked zone into staging.");
            var workspace = session.Workspace;
            using var source = saved != null ? OpenFrameSource(saved.Path)
                : workspace.IsBlank ? null : OpenFrameSource(workspace.SourcePath);
            var original = source == null || saved?.Frames != null || workspace.IsBlank ? null : workspace.LoadedZone;
            var policy = request.FastCompression ? FastFilePackagingPolicy.Fast : FastFilePackagingPolicy.Canonical;
            return fs.WriteTemporaryFile(directory, name, output =>
            {
                savedFrames = packager.WriteLinkedZone(output, link, header, original, source, token, policy,
                    saved?.Frames, captureFrames: true);
                Report(SaveAsStage.WritingTemporary, "Finalizing the staged fastfile candidate.");
            });
        }

        private static FileStream? OpenFrameSource(string path)
        {
            // The open revision is self-contained even if the original file is gone.
            try { return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }

        private string? Save(ZoneLinker linker, FastFilePackager packager, string path)
        {
            token.ThrowIfCancellationRequested();
            var (revision, streams, saved, reuseZone, updateHeader) = session.CaptureSaveInputs();
            var header = revision.HeaderMetadata;
            var name = Path.GetFileName(path);
            staging = fs.CreateTemporarySiblingDirectory(path);
            if (reuseZone && saved != null && fs.FileExists(saved.Path) &&
                (!updateHeader || saved.Header.Magic == header.Magic && saved.Header.Version == header.Version))
            {
                // Preserve the file's own script-string order, independent of runtime dependency handles.
                if (updateHeader)
                {
                    Report(SaveAsStage.WritingTemporary, "Updating the fastfile header.");
                    using var source = OpenFrameSource(saved.Path);
                    if (source != null && SHA256.HashData(source).AsSpan().SequenceEqual(saved.Digest.Span))
                    {
                        header = header with { FileCreationTimeRaw = checked((ulong)DateTime.UtcNow.ToFileTimeUtc()) };
                        candidate = fs.WriteTemporaryFile(staging, name,
                            output => FastFilePackager.CopyWithHeader(output, source, saved.Header, header));
                    }
                }
                else
                {
                    Report(SaveAsStage.WritingTemporary, "Copying the unchanged fastfile into staging.");
                    candidate = fs.WriteTemporaryCopy(staging, name, saved.Path);
                    if (!candidate.ContentSha256.Span.SequenceEqual(saved.Digest.Span))
                    {
                        // The path now names different content. Reconstruct from the open revision instead.
                        fs.RollbackFile(candidate);
                        candidate = null;
                    }
                }
                if (candidate != null) savedFrames = saved.Frames;
            }
            if (candidate is null)
            {
                header = header with { FileCreationTimeRaw = checked((ulong)DateTime.UtcNow.ToFileTimeUtc()) };
                candidate = WriteLinked(linker, packager, revision, header, saved, staging, name);
                if (candidate is null) return null;
            }
            string image = NativeStreamPackageBuilder.ImageName(path), sound = NativeStreamPackageBuilder.SoundName(path);
            Stage(staging, path, "image", image, streams.ImagePath);
            Stage(staging, path, "sound", sound, streams.SoundPath);

            Report(SaveAsStage.VerifyingCandidate, "Fresh-loading the flushed fastfile candidate.");
            var (memory, savedHeader) = Reload(session.Workspace, path, candidate.Path);
            if (request.CandidateValidator is { } validator)
            {
                Report(SaveAsStage.VerifyingCandidate, "Applying caller candidate constraints.");
                var errors = validator.Validate(candidate.Path, token)
                    ?? throw new InvalidDataException("The Save As candidate validator returned no result.");
                int previous = messages.Count;
                messages.AddRange(errors.Where(message => !string.IsNullOrWhiteSpace(message)));
                if (messages.Count > previous) return null;
            }

            Report(SaveAsStage.Committing, "Preparing to publish the validated fastfile and its packages.");
            recovery = OpenDestination(path);
            foreach (var package in unchangedPackages) TransactionalSaveFileSystem.CheckIdentity(package);
            PrepareBackups(staging);
            SaveJournal? journal = null;
            if (sidecars.Count > 0)
            {
                using var previous = TransactionalSaveFileSystem.OpenForRecovery(path);
                var changes = sidecars.Select(item => SaveFileChange.Capture(item.Pending, item.Previous)).ToArray();
                journal = new(staging.Id, SaveFileChange.Capture(candidate, previous), changes);
            }
            var published = new SavedFastFile(path, candidate.ContentSha256, savedHeader, memory, savedFrames);
            if (session.CommitSaveIfCurrentRevision(revision.Revision, header, published,
                () => Publish(path, candidate, recovery, journal))) return path;
            messages.Add($"Semantic revision {revision.Revision} became stale before publication.");
            return null;
        }

        private void Stage(TransactionalSaveDirectory directory, string destination, string kind, string name, string? source)
        {
            if (source == null) return;
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(Path.GetDirectoryName(destination)!, name);
            // The loader can resolve a staged file's packages in its parent directory.
            // Custom validators may expect physical siblings, so keep staging those.
            if (request.AllowOverwrite && request.CandidateValidator == null &&
                TransactionalSaveFileSystem.ExistsForRecovery(path) &&
                new FileInfo(path).Length == new FileInfo(source).Length)
            {
                using var input = File.OpenRead(source);
                var digest = SHA256.HashData(input);
                if (TransactionalSaveFileSystem.OpenForRecovery(path) is { } existing)
                {
                    if (existing.ContentSha256.Span.SequenceEqual(digest))
                    {
                        unchangedPackages.Add(existing);
                        return;
                    }
                    existing.Dispose();
                }
            }
            sidecars.Add(new(kind, path, fs.WriteTemporaryCopy(directory, name, source)));
        }

        // Finish all fallible backup I/O before the first destination move. An unchanged
        // package can stay in place even when the fastfile itself is being replaced.
        private void PrepareBackups(TransactionalSaveDirectory directory)
        {
            for (int i = sidecars.Count - 1; i >= 0; --i)
            {
                token.ThrowIfCancellationRequested();
                var item = sidecars[i];
                if (!TransactionalSaveFileSystem.ExistsForRecovery(item.Path)) continue;
                if (!request.AllowOverwrite)
                    throw new IOException($"Save destination sidecar '{Path.GetFileName(item.Path)}' already exists and overwrite was not approved.");
                string backup = SaveFileChange.BackupName(Path.GetFileName(item.Path));
                item.Previous = fs.WriteTemporaryCopy(directory, backup, item.Path);
                if (item.Pending.Length != item.Previous.Length ||
                    !item.Pending.ContentSha256.Span.SequenceEqual(item.Previous.ContentSha256.Span)) continue;
                Finish(item.Pending, item.Kind + " package", discard: true);
                Finish(item.Previous, item.Kind + " package backup", discard: true);
                sidecars.RemoveAt(i);
            }
        }

        private void Publish(string path, TransactionalSaveFile fastFile, SaveRecovery recovery, SaveJournal? journal)
        {
            token.ThrowIfCancellationRequested();
            if (journal != null) recovery.Record(journal);
            foreach (var item in sidecars)
                fs.CommitTemporaryFile(item.Pending, item.Path, overwrite: item.Previous is not null);
            fs.CommitTemporaryFile(fastFile, path, request.AllowOverwrite);
            committed = true;
        }

        private (ZoneMemoryBreakdown Memory, DbHeader Header) Reload(FastFileWorkspace workspace,
            string destinationPath, string candidatePath)
        {
            ArgumentNullException.ThrowIfNull(workspace);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
            token.ThrowIfCancellationRequested();
            using var loader = new DbLoadSession();
            var name = Path.GetFileNameWithoutExtension(destinationPath);
            string? root = workspace.IsBlank || !name.StartsWith("mp_", StringComparison.OrdinalIgnoreCase)
                ? null : DbZoneCatalog.ResolveDependencyDirectory(workspace.SourcePath);
            using var access = new SaveReadScope(candidatePath, root);
            LoadedXZone zone;
            if (root == null)
            {
                zone = DbDefaultZoneDependencyLoader.LoadIsolatedCandidateForValidation(loader, candidatePath);
            }
            else
            {
                zone = DbDefaultZoneDependencyLoader.LoadDefaultMpCandidateForValidation(loader, name,
                    candidatePath, root, access.AdditionalDirectories);
            }
            token.ThrowIfCancellationRequested();
            var roots = zone.FreezeLinkRoots();
            token.ThrowIfCancellationRequested();
            return (ZoneMemoryBreakdown.FromLoaded(zone, roots), zone.Header);
        }

        private bool Cleanup(Action action, string diagnostic)
        {
            try { action(); return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                messages.Add($"{diagnostic}: {error.Message}");
                return false;
            }
        }

        private void Finish(TransactionalSaveFile file, string kind, bool discard)
        {
            if (discard)
                Cleanup(() => fs.RollbackFile(file), $"Could not remove the staged {kind} '{file.Path}'");
            else
                Cleanup(file.Dispose, $"Could not release the Save As file handle for '{file.Path}'");
        }
    }
}
