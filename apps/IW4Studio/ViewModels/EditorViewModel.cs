using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Editors.Image;
using IW4.Studio.Documents;
using IW4.Game.Assets;
using IW4.Formats.D3dbsp;
using IW4.Game.Zone;

namespace IW4.Studio.Desktop.ViewModels;

/// <summary>
/// Document-driven Desktop explorer and editor host. Opened dependency content
/// remains catalog-backed, while target ownership follows the live editing
/// document. Runtime pool state is never used as an authoring authority.
/// </summary>
public sealed class EditorViewModel : ObservableObject, IDisposable
{
    private readonly AssetAuthoringAdapterRegistry _authoringRegistry;
    private readonly AssetEditorViewRegistry _viewRegistry;
    private Dictionary<AssetExplorerItemIdentity, AssetExplorerEntryViewModel> _entriesByIdentity = [];
    private readonly Dictionary<EditorHostKey, AssetEditorHostViewModel> _editorHosts = [];
    private AssetEditorHostViewModel? _selectedEditorHost;
    private AssetExplorerItemIdentity? _selectedIdentity;
    private WorkspaceAssetAccess? _selectedAccessOverride;
    private BaseAsset? _selectedDefinitionOverride;
    private bool _disposed;

    public EditorViewModel(
        FastFileWorkspace workspace,
        FastFileEditingSession editingSession,
        AssetAuthoringAdapterRegistry? authoringRegistry = null,
        AssetEditorViewRegistry? viewRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(editingSession);
        if (!ReferenceEquals(editingSession.Workspace, workspace))
        {
            throw new ArgumentException(
                "The editing session belongs to another fastfile workspace.",
                nameof(editingSession));
        }

        Workspace = workspace;
        EditingSession = editingSession;
        _authoringRegistry = authoringRegistry ?? AssetAuthoringAdapterRegistry.CreateDefault();
        _viewRegistry = viewRegistry ?? AssetEditorViewRegistry.CreateDefault(
            workspace: workspace);
        AddableAssetTypes = _authoringRegistry.AddableAssetTypes;
        TargetFileName = Path.GetFileName(workspace.SourcePath);
        TargetPath = Path.GetFullPath(workspace.SourcePath);
        ModeName = workspace.ZonePlanProfileName is null
            ? "Single file"
            : workspace.ZonePlanProfileName + " dependencies";
        CatalogEntries = Array.Empty<AssetExplorerEntryViewModel>();
        RebuildCatalogEntries(notify: false);
        EditingSession.TargetRowsChanged += EditingSession_TargetRowsChanged;
    }

    public FastFileWorkspace Workspace { get; }

    public FastFileEditingSession EditingSession { get; }

    public IReadOnlyList<XAssetType> AddableAssetTypes { get; }

    public IReadOnlyList<AssetExplorerEntryViewModel> CatalogEntries { get; private set; }

    public string TargetFileName { get; }

    public string TargetPath { get; }

    public string ModeName { get; }

    public AssetEditorHostViewModel? SelectedEditorHost
    {
        get => _selectedEditorHost;
        private set => SetProperty(ref _selectedEditorHost, value);
    }

    public string? ValidateNewAssetName(XAssetType assetType, string name) =>
        EditingSession.ValidateNewAssetName(assetType, name);

    public WorkspaceAssetCatalogEntry AddAsset(
        XAssetType assetType,
        string name) =>
        _authoringRegistry.AddAsset(EditingSession, assetType, name);

    public void RefreshAfterSave()
    {
        foreach (AssetEditorHostViewModel editorHost in _editorHosts.Values)
        {
            editorHost.RefreshState();
            if (editorHost.HostedViewModel is MaterialEditorViewModel material)
                material.RefreshSessionState();
            if (editorHost.HostedViewModel is ImageEditorViewModel image)
                image.RefreshSessionState();
            if (editorHost.HostedViewModel is VehicleEditorViewModel vehicle)
                vehicle.RefreshSavedValues();
            if (editorHost.HostedViewModel is PhysCollmapEditorViewModel collision)
                collision.RefreshSessionState();
            if (editorHost.HostedViewModel is XModelSurfsEditorViewModel surfaces)
                surfaces.RefreshSessionState();
            if (editorHost.HostedViewModel is SndCurveEditorViewModel curve)
                curve.RefreshSessionState();
            if (editorHost.HostedViewModel is LoadedSoundEditorViewModel sound)
                sound.RefreshWorkspace();
            if (editorHost.HostedViewModel is ImpactFxEditorViewModel impacts)
                impacts.RefreshWorkspace();
            if (editorHost.HostedViewModel is LeaderboardEditorViewModel leaderboard)
                leaderboard.RefreshWorkspace();
            if (editorHost.HostedViewModel is AddonMapEntsEditorViewModel mission)
                mission.RefreshWorkspace();
        }
    }

    public AssetEditorHostViewModel SelectEntry(
        AssetExplorerItemIdentity identity) =>
        SelectEntry(identity, null, null);

    internal AssetEditorHostViewModel SelectReadOnlyEntry(
        AssetExplorerItemIdentity identity,
        BaseAsset definition) =>
        SelectEntry(
            identity,
            WorkspaceAssetAccess.ReadOnly,
            definition ?? throw new ArgumentNullException(nameof(definition)));

    public void DeactivateSelection()
    {
        _selectedIdentity = null;
        _selectedAccessOverride = null;
        _selectedDefinitionOverride = null;
        SelectedEditorHost = null;
    }

    public void CloseEditor(AssetEditorHostViewModel editorHost)
    {
        ArgumentNullException.ThrowIfNull(editorHost);
        EditorHostKey? cachedKey = _editorHosts
            .Where(pair => ReferenceEquals(pair.Value, editorHost))
            .Select(pair => (EditorHostKey?)pair.Key)
            .FirstOrDefault();
        if (cachedKey is not { } key || !_editorHosts.Remove(key))
            return;

        editorHost.Dispose();
        if (ReferenceEquals(SelectedEditorHost, editorHost))
        {
            _selectedIdentity = null;
            _selectedAccessOverride = null;
            _selectedDefinitionOverride = null;
            SelectedEditorHost = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        EditingSession.TargetRowsChanged -= EditingSession_TargetRowsChanged;
        foreach (AssetEditorHostViewModel editorHost in _editorHosts.Values)
            editorHost.Dispose();
        _editorHosts.Clear();
        EditingSession.Dispose();
    }

    private void EditingSession_TargetRowsChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
            RebuildCatalogEntries(notify: true);
    }

    private void RebuildCatalogEntries(bool notify)
    {
        WorkspaceAssetCatalogEntry[] entries =
        [
            .. EditingSession.Document.Rows,
            .. Workspace.AssetCatalog.DependencyEntries
        ];
        Dictionary<AssetExplorerItemIdentity, AssetExplorerEntryViewModel> previous =
            _entriesByIdentity;
        AssetExplorerEntryViewModel[] rebuilt = entries
            .Select(entry =>
            {
                AssetExplorerItemIdentity identity =
                    AssetExplorerItemIdentity.From(entry);
                return previous.TryGetValue(
                           identity,
                           out AssetExplorerEntryViewModel? existing) &&
                       ReferenceEquals(existing.Entry, entry)
                    ? existing
                    : new AssetExplorerEntryViewModel(
                        entry,
                        _viewRegistry.TryGetFactory(
                            entry.AssetType,
                            entry.OriginalName ?? entry.NormalizedName,
                            out _));
            })
            .ToArray();
        var rebuiltByIdentity = rebuilt.ToDictionary(entry => entry.Identity);

        if (_editorHosts.Count != 0)
        {
            HashSet<EditorHostKey> liveHostKeys = rebuilt
                .SelectMany(entry => new[]
                {
                    EditorHostKey.From(entry, isRuntimePreview: false),
                    EditorHostKey.From(entry, isRuntimePreview: true)
                })
                .ToHashSet();
            EditorHostKey[] removedHostKeys = _editorHosts
                .Where(pair =>
                    !liveHostKeys.Contains(pair.Key) ||
                    !rebuiltByIdentity.ContainsKey(pair.Value.Entry.Identity))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (EditorHostKey key in removedHostKeys)
            {
                if (_editorHosts.Remove(key, out AssetEditorHostViewModel? host))
                    host.Dispose();
            }
        }

        if (_selectedIdentity is { } selectedIdentity &&
            !rebuiltByIdentity.ContainsKey(selectedIdentity))
        {
            _selectedIdentity = null;
            _selectedAccessOverride = null;
            _selectedDefinitionOverride = null;
            SelectedEditorHost = null;
        }

        _entriesByIdentity = rebuiltByIdentity;
        CatalogEntries = Array.AsReadOnly(rebuilt);
        if (_selectedIdentity is { } liveSelectedIdentity)
        {
            _ = SelectEntry(
                liveSelectedIdentity,
                _selectedAccessOverride,
                _selectedDefinitionOverride);
        }

        if (notify)
            OnPropertyChanged(nameof(CatalogEntries));
    }

    private AssetEditorHostViewModel SelectEntry(
        AssetExplorerItemIdentity identity,
        WorkspaceAssetAccess? accessOverride,
        BaseAsset? definitionOverride)
    {
        ThrowIfDisposed();
        if (!_entriesByIdentity.TryGetValue(identity, out AssetExplorerEntryViewModel? entry))
        {
            throw new KeyNotFoundException("The selected explorer identity is not part of this workspace catalog.");
        }
        if (definitionOverride is not null &&
            accessOverride != WorkspaceAssetAccess.ReadOnly)
        {
            throw new ArgumentException(
                "An alternate definition can be presented only through a read-only editor surface.",
                nameof(definitionOverride));
        }

        AssetExplorerEntryViewModel hostEntry = ResolveEditorHostEntry(entry);
        WorkspaceAssetAccess surfaceAccess = accessOverride ?? hostEntry.Access;
        bool isRuntimePreview = accessOverride == WorkspaceAssetAccess.ReadOnly;
        _selectedIdentity = identity;
        _selectedAccessOverride = accessOverride;
        _selectedDefinitionOverride = definitionOverride;
        if (surfaceAccess == WorkspaceAssetAccess.Editable &&
            identity.TargetRowIdentity is { } targetRow)
        {
            _ = EditingSession.Document.GetRow(targetRow);
        }

        EditorHostKey editorHostKey = EditorHostKey.From(
            entry,
            isRuntimePreview);
        BaseAsset? surfaceDefinitionOverride =
            EditorHostKey.TryGetD3dbspName(entry, out _)
                ? null
                : definitionOverride;
        if (!_editorHosts.TryGetValue(editorHostKey, out var editorHost) ||
            NeedsNewHost(editorHost, hostEntry, surfaceDefinitionOverride))
        {
            var previous = editorHost;
            editorHost = CreateEditorHost(hostEntry, surfaceAccess, surfaceDefinitionOverride);
            _editorHosts[editorHostKey] = editorHost;
            previous?.Dispose();
        }

        SelectedEditorHost = editorHost;
        return editorHost;
    }

    private bool NeedsNewHost(
        AssetEditorHostViewModel host,
        AssetExplorerEntryViewModel entry,
        BaseAsset? definitionOverride)
    {
        if (!ReferenceEquals(host.Entry.Entry, entry.Entry))
            return true;
        if (!entry.HasUsableEditor)
            return false;
        if (definitionOverride is not null && !ReferenceEquals(host.Surface.Definition, definitionOverride))
            return true;

        // Read-only viewers capture a definition, while editable hosts own a live draft.
        return host.Surface is StructuralAssetInspector &&
            (!host.HasHostedEditor || host.OpenedAtRevision != EditingSession.Revision);
    }

    private AssetEditorHostViewModel CreateEditorHost(
        AssetExplorerEntryViewModel entry,
        WorkspaceAssetAccess surfaceAccess,
        BaseAsset? definitionOverride)
    {
        long revision = EditingSession.Revision;
        if (!entry.HasUsableEditor)
            return new AssetEditorHostViewModel(entry, new StructuralAssetInspector(entry.Entry), null, revision);

        AssetEditorSurface surface = surfaceAccess == WorkspaceAssetAccess.ReadOnly
            ? _authoringRegistry.CreateReadOnlySurface(
                EditingSession,
                entry.Entry,
                definitionOverride)
            : _authoringRegistry.CreateSurface(EditingSession, entry.Entry);
        return new AssetEditorHostViewModel(entry, surface, _viewRegistry.Create(surface), revision);
    }

    private AssetExplorerEntryViewModel ResolveEditorHostEntry(
        AssetExplorerEntryViewModel selectedEntry)
    {
        if (!EditorHostKey.TryGetD3dbspName(selectedEntry, out string? normalizedName))
            return selectedEntry;

        return CatalogEntries
            .Where(entry =>
                (selectedEntry.IsTargetRow || !entry.IsTargetRow) &&
                EditorHostKey.TryGetD3dbspName(entry, out string? candidateName) &&
                string.Equals(candidateName, normalizedName, StringComparison.Ordinal))
            .OrderBy(entry => entry.HasUsableEditor ? 0 : 1)
            .ThenBy(entry => entry.IsTargetRow ? 0 : 1)
            .ThenBy(entry => entry.AssetType == XAssetType.GfxMap ? 0 : 1)
            .ThenBy(entry => entry.AssetType)
            .First();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(EditorViewModel));
    }

    private readonly record struct EditorHostKey(
        AssetExplorerItemIdentity? Identity,
        string? D3dbspNormalizedName,
        bool IsRuntimePreview)
    {
        public static EditorHostKey From(
            AssetExplorerEntryViewModel entry,
            bool isRuntimePreview) =>
            TryGetD3dbspName(entry, out string? normalizedName)
                ? new EditorHostKey(
                    Identity: null,
                    normalizedName,
                    isRuntimePreview || !entry.IsTargetRow)
                : new EditorHostKey(
                    entry.Identity,
                    D3dbspNormalizedName: null,
                    isRuntimePreview);

        public static bool TryGetD3dbspName(
            AssetExplorerEntryViewModel entry,
            out string? normalizedName)
        {
            ArgumentNullException.ThrowIfNull(entry);
            normalizedName = entry.NormalizedName;
            return D3dbspAssetTypeFacts.IsMultiplayerType(entry.AssetType) &&
                   D3dbspAssetTypeFacts.IsD3dbspName(entry.Name) &&
                   !string.IsNullOrWhiteSpace(normalizedName);
        }
    }
}
