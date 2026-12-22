using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.Zone;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;

namespace IW4.Studio.Documents;

public enum SaveAsStage { Linking, Packaging, WritingTemporary, VerifyingCandidate, Committing }
public sealed record SaveAsProgress(SaveAsStage Stage, string Message);

// Lets callers inspect a flushed candidate before publication.
public interface ITransactionalSaveCandidateValidator
{
    IReadOnlyList<string> Validate(string candidatePath, CancellationToken cancellationToken = default);
}

public sealed record SaveAsRequest(string DestinationPath, bool AllowOverwrite,
    FastFilePackagingPolicy? PackagingPolicy = null, ITransactionalSaveCandidateValidator? CandidateValidator = null);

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

// Links one immutable revision and publishes the fastfile with its sidecars
// through a staged, rollback-capable filesystem transaction.
public sealed class TransactionalSaveAsService
{
    private static readonly object[] locks = Enumerable.Range(0, 64).Select(i => new object()).ToArray();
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

    public SaveAsResult SaveAs(FastFileEditingSession session, SaveAsRequest request,
        IProgress<SaveAsProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationPath);
        try
        {
            var path = storage.GetFullPath(request.DestinationPath);
            var folder = TransactionalSaveFileSystem.Parent(path);
            var image = NativeStreamPackageBuilder.ImageName(path);
            var key = Path.Combine(storage.ResolveExistingDirectoryPath(folder), image);
            // The map and its _load file can overwrite the same image package.
            lock (locks[StringComparer.OrdinalIgnoreCase.GetHashCode(key) & (locks.Length - 1)])
            {
                ArgumentNullException.ThrowIfNull(session);
                session.ThrowIfDisposed();
                return new Publication(storage, request, session, progress, cancellationToken).Run(linker, pack);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(false, false, null, [Explain(error)]);
        }
    }

    private static string Explain(Exception error) => $"{error.GetType().Name}: {error.Message}";

    private sealed class Sidecar(string kind, string path, TransactionalSaveFile file)
    {
        public readonly string Kind = kind, Path = path;
        public TransactionalSaveFile? Pending = file;
        public TransactionalSaveFile? Previous;
        public bool Installed;
    }

    private sealed class Publication(ITransactionalSaveFileSystem fs, SaveAsRequest request,
        FastFileEditingSession session, IProgress<SaveAsProgress>? progress, CancellationToken token)
    {
        private readonly List<string> messages = [];
        private readonly List<Sidecar> sidecars = [];
        private TransactionalSaveDirectory? staging;
        private TransactionalSaveFile? candidate;

        public SaveAsResult Run(ZoneLinker linker, FastFilePackager packager)
        {
            bool cancelled = false;
            string? path = null;
            try
            {
                var destination = Save(linker, packager);
                CleanUpStaging();
                path = destination;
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
            finally { CleanUpStaging(); }
            return new(path != null, cancelled, path, messages);
        }

        private void CleanUpStaging()
        {
            foreach (var item in sidecars) Undo(item);
            Discard(ref candidate, "fastfile");
            if (Take(ref staging) is { } folder)
                Cleanup(() => fs.DeleteTemporaryDirectory(folder),
                    $"Could not remove Save As staging directory '{folder.Path}'");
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
                fs.FileExists(source) && SameFile(fs.GetFullPath(source), path))
                path = fs.ResolveExistingFilePath(source);
            if (fs.FileExists(path) && !request.AllowOverwrite)
                throw new IOException(TransactionalSaveFileSystem.Conflict);
            return path;
        }

        private bool SameFile(string source, string target)
        {
            if (source == target) return true;
            if (!fs.FileExists(source)) return false;
            var physical = fs.ResolveExistingFilePath(source);
            return physical == target || fs.FileExists(target) && fs.ResolveExistingFilePath(target) == physical;
        }

        private void Report(SaveAsStage stage, string message)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(stage, message));
        }

        private string? Save(ZoneLinker linker, FastFilePackager packager)
        {
            var revision = session.CaptureRevision();
            var path = Destination();
            Report(SaveAsStage.Linking, $"Canonically linking semantic revision {revision.Revision}.");
            var link = linker.Link(revision.LinkRequest);
            messages.AddRange(link.Errors);
            if (!link.Succeeded || link.DecodedBytes is not { } zone) return null;

            Report(SaveAsStage.Packaging, "Packaging the linked zone.");
            var header = revision.HeaderMetadata with { FileCreationTimeRaw = checked((ulong)DateTime.UtcNow.ToFileTimeUtc()) };
            var packed = packager.PackageGreenfield(zone, link.LanguageMask, link.SelectedLanguageMask,
                link.ImageStreamLanguageTables, request.PackagingPolicy, header);
            foreach (var error in packed.Errors) messages.Add($"{error.Code}: {error.Message}");
            if (!packed.Succeeded || packed.Bytes is not { } data) return null;

            Report(SaveAsStage.WritingTemporary, "Writing and flushing the staged fastfile candidate.");
            staging = fs.CreateTemporarySiblingDirectory(path);
            candidate = fs.WriteTemporaryFile(staging, Path.GetFileName(path), data.Span);
            var streams = session.GetNativeStreamPackageBase();
            string image = NativeStreamPackageBuilder.ImageName(path), sound = NativeStreamPackageBuilder.SoundName(path);
            Stage(path, "image", image, streams.ImagePackage);
            Stage(path, "sound", sound, streams.SoundPackage);

            Report(SaveAsStage.VerifyingCandidate, "Fresh-loading the flushed canonical candidate.");
            Reload(session.Workspace, path, candidate.Path);
            if (request.CandidateValidator is { } validator)
            {
                Report(SaveAsStage.VerifyingCandidate, "Applying caller candidate constraints.");
                var errors = validator.Validate(candidate.Path, token)
                    ?? throw new InvalidDataException("The Save As candidate validator returned no result.");
                int previous = messages.Count;
                messages.AddRange(errors.Where(message => !string.IsNullOrWhiteSpace(message)));
                if (messages.Count > previous) return null;
            }

            Report(SaveAsStage.Committing, "Atomically publishing the fastfile.");
            if (session.CommitSaveIfCurrentRevision(revision.Revision, header, () => Publish(path))) return path;
            messages.Add($"Semantic revision {revision.Revision} became stale before publication.");
            return null;
        }

        private void Stage(string destination, string kind, string name, byte[]? bytes)
        {
            if (bytes == null) return;
            var path = Path.Combine(Path.GetDirectoryName(destination)!, name);
            if (fs.FileExists(path) && !request.AllowOverwrite)
                throw new IOException($"Save destination sidecar '{name}' already exists and overwrite was not approved.");
            sidecars.Add(new(kind, path, fs.WriteTemporaryFile(staging!, name, bytes)));
        }

        private void Publish(string path)
        {
            foreach (var item in sidecars)
            {
                if (fs.FileExists(item.Path))
                    item.Previous = fs.WriteTemporaryCopy(staging!, $".{Guid.NewGuid():N}.{item.Kind}.bak", item.Path);
                fs.CommitTemporaryFile(item.Pending!, item.Path, request.AllowOverwrite);
                item.Installed = true;
            }
            fs.CommitTemporaryFile(candidate!, path, request.AllowOverwrite);
            Release(Take(ref candidate)!);
            foreach (var item in sidecars) Release(Take(ref item.Pending)!);
            foreach (var item in sidecars) Discard(ref item.Previous, $"{item.Kind} package backup");
            sidecars.Clear();
        }

        private void Reload(FastFileWorkspace workspace, string destinationPath, string candidatePath)
        {
            ArgumentNullException.ThrowIfNull(workspace);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
            token.ThrowIfCancellationRequested();
            using var loader = new DbLoadSession();
            var name = Path.GetFileNameWithoutExtension(destinationPath);
            LoadedXZone zone;
            if (workspace.IsBlank || !name.StartsWith("mp_", StringComparison.OrdinalIgnoreCase))
            {
                zone = loader.DB_LoadXZone(candidatePath, XZoneFlags.DB_ZONE_DEV, captureZoneObject: false);
                DbDefaultZoneDependencyLoader.ValidatePs3VertexShaderCapacity(loader, name);
            }
            else
            {
                var root = DbZoneCatalog.ResolveDependencyDirectory(workspace.SourcePath);
                zone = DbDefaultZoneDependencyLoader.LoadDefaultMpCandidateForValidation(loader, name,
                    candidatePath, root, DbZoneCatalog.ResolveAdditionalDependencyDirectories(root));
            }
            token.ThrowIfCancellationRequested();
            _ = zone.FreezeLinkRoots();
            token.ThrowIfCancellationRequested();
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

        private static T? Take<T>(ref T? owned) where T : class
        {
            var value = owned;
            owned = null;
            return value;
        }

        private void Discard(ref TransactionalSaveFile? pending, string kind)
        {
            if (Take(ref pending) is { } file)
                Cleanup(() => fs.RollbackFile(file), $"Could not roll back the operation-created {kind} '{file.Path}'");
        }

        private void Release(TransactionalSaveFile file) =>
            Cleanup(file.Dispose, $"Published '{file.Path}', but releasing its file handle failed");

        private void Undo(Sidecar item)
        {
            string kind = $"{item.Kind} package";
            if (!item.Installed || Take(ref item.Pending) is not { } published)
            {
                Discard(ref item.Pending, kind);
                Discard(ref item.Previous, kind + " backup");
            }
            else if (Take(ref item.Previous) is { } saved)
            {
                var diagnostic = $"Could not restore the previous {kind} '{item.Path}'";
                if (Cleanup(() => fs.CommitTemporaryFile(saved, item.Path, true), diagnostic))
                {
                    if (!Cleanup(saved.Dispose, diagnostic)) Release(saved);
                }
                else Cleanup(saved.Dispose, diagnostic);
                Release(published);
            }
            else if (!Cleanup(() => fs.RollbackFile(published), $"Could not remove the operation-published {kind} '{item.Path}'"))
                Release(published);
        }
    }
}
