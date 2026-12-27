using IW4.Game.Assets.Image;
using IW4.Game.Assets.Sound;
using IW4.Runtime.Assets.Images;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Runtime.Assets;
using IW4.Runtime.Assets.Sound;

namespace IW4.Studio.Documents;

/// <summary>
/// An imported or blank semantic fastfile workspace. At most one editing
/// session may own it. Imported workspaces retain their loaded runtime view
/// only for current workbench consumers; the editing state is linker-owned.
/// </summary>
public sealed class FastFileWorkspace : IDisposable
{
    private readonly DbLoadSession? _loadSession;
    private FastFileEditingSession? _editingSessionOwner;
    private bool _disposed;

    internal FastFileWorkspace(
        FastFileDocument document,
        DbLoadSession? loadSession = null,
        IReadOnlyList<WorkspaceZone>? loadedZones = null,
        string? zonePlanProfileName = null,
        FastFileDependencyGraph? dependencyGraph = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.IsBlank != (loadSession is null))
        {
            throw new ArgumentException(
                "Only imported workspaces can retain a DB load session.",
                nameof(loadSession));
        }

        Document = document;
        _loadSession = loadSession;
        LoadedZones = Array.AsReadOnly((loadedZones ?? (document.IsBlank
            ? []
            : [new WorkspaceZone(document.LoadedZone, document.SourcePath, true, true)])).ToArray());
        ActiveZones = Array.AsReadOnly(LoadedZones.Where(zone => zone.IsActive).ToArray());
        ZonePlanProfileName = zonePlanProfileName;
        foreach (WorkspaceZone zone in LoadedZones)
            PeakDependencyMemory += zone.PeakDependencyContribution;
        DependencyGraph = dependencyGraph ?? (document.IsBlank
            ? null
            : new FastFileDependencyGraph([new FastFileDependencyNode(
                document.SourcePath, DbDependencyRequestLoadStatus.Loaded, true)]));
        AssetCatalog = WorkspaceAssetCatalog.Create(document, LoadedZones);
    }

    public FastFileDocument Document { get; }
    public WorkspaceAssetCatalog AssetCatalog { get; }
    public bool IsBlank => Document.IsBlank;
    public string SourcePath => Document.SourcePath;
    public LoadedXZone LoadedZone => Document.LoadedZone;
    public ZoneLinkRequest InitialLinkRequest => Document.InitialLinkRequest;
    public IReadOnlyList<WorkspaceZone> LoadedZones { get; }
    public IReadOnlyList<WorkspaceZone> ActiveZones { get; }
    public string? ZonePlanProfileName { get; }
    public Ps3ZoneMemory PeakDependencyMemory { get; }
    public FastFileDependencyGraph? DependencyGraph { get; }

    public WorkspaceZone? FindActiveDependency(string logicalName) =>
        ActiveZones.SingleOrDefault(zone => !zone.IsTarget &&
            zone.LogicalZoneName.Equals(logicalName, StringComparison.OrdinalIgnoreCase));

    public TAsset? GetSingleTargetAsset<TAsset>() where TAsset : class =>
        LoadedZone.GetSingleAsset<TAsset>();

    public IGfxImagePayloadResolver? FindPackageImageResolver(GfxImageAsset image) =>
        _editingSessionOwner?.FindPackageStreamOwner(image)?.ImagePayloadResolver;

    public bool TryGetSoundPayloadResolver(
        AssetEditorSurface surface,
        out ISoundPayloadResolver resolver,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(surface);
        WorkspaceAssetCatalogEntry entry = surface.Entry;

        if (surface.Definition is not SoundAliasListAsset sound)
        {
            resolver = UnavailableSoundPayloadResolver.Instance;
            reason = "The selected Sound has no materialized definition.";
            return false;
        }

        if (entry.Definition is SoundAliasListAsset baseline &&
            _editingSessionOwner?.FindPackageStreamOwner(baseline) is { } packaged)
        {
            resolver = packaged.SoundPayloadResolver;
            reason = string.Empty;
            return true;
        }
        return TryGetSoundPayloadResolver(
            sound,
            entry.ResolvedProvider?.ProviderId,
            entry.OriginalName ?? entry.NormalizedName,
            out resolver,
            out reason);
    }

    public bool TryGetSoundPayloadResolver(
        SoundAliasListAsset sound,
        out ISoundPayloadResolver resolver,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(sound);
        return TryGetSoundPayloadResolver(
            sound,
            preferredProviderId: null,
            sound.AliasName,
            out resolver,
            out reason);
    }

    internal bool TryGetSoundPayloadResolver(
        SoundAliasListAsset sound,
        long? preferredProviderId,
        string? displayName,
        out ISoundPayloadResolver resolver,
        out string reason)
    {
        if (_editingSessionOwner?.FindPackageStreamOwner(sound) is { } packageZone)
        {
            resolver = packageZone.SoundPayloadResolver;
            reason = string.Empty;
            return true;
        }
        IEnumerable<XAssetProviderContribution> providers = LoadedZones.Count == 0
            ? []
            : LoadedZones[0].LoadResult.Context.AssetPool.Slots
                .SelectMany(slot => slot.Providers)
                .Where(provider =>
                    provider.AssetType == XAssetType.Sound &&
                    !provider.IsReferencePlaceholder);
        XAssetProviderContribution? owningProvider =
            providers.FirstOrDefault(provider =>
                ReferenceEquals(provider.Asset, sound)) ??
            (preferredProviderId is { } providerId
                ? providers.FirstOrDefault(provider =>
                    provider.Id.Value == providerId)
                : null);
        if (owningProvider is not null)
        {
            WorkspaceZone? zone = LoadedZones.FirstOrDefault(candidate =>
                candidate.LoadResult.Context.ZoneOwner == owningProvider.Owner);
            if (zone is not null)
            {
                resolver = zone.LoadResult.SoundPayloadResolver;
                reason = string.Empty;
                return true;
            }
        }

        resolver = UnavailableSoundPayloadResolver.Instance;
        reason = $"The provider zone for Sound '{displayName ?? "<unnamed>"}' is not available.";
        return false;
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(FastFileWorkspace));
    }

    internal void ClaimEditingSession(FastFileEditingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ThrowIfDisposed();
        if (_editingSessionOwner is not null)
        {
            throw new InvalidOperationException(
                "A fastfile workspace can be owned by only one editing session.");
        }

        _editingSessionOwner = session;
    }

    internal void DisposeEditingSession(FastFileEditingSession session)
    {
        if (!ReferenceEquals(_editingSessionOwner, session))
            throw new InvalidOperationException("The editing session does not own this workspace.");

        try
        {
            DisposeCore();
        }
        finally
        {
            _editingSessionOwner = null;
        }
    }

    public void Dispose()
    {
        if (_editingSessionOwner is not null)
        {
            throw new InvalidOperationException(
                "The workspace is owned by an editing session and must be disposed through that session.");
        }

        DisposeCore();
    }

    private void DisposeCore()
    {
        if (_disposed)
            return;

        _loadSession?.Dispose();
        _disposed = true;
    }
}
