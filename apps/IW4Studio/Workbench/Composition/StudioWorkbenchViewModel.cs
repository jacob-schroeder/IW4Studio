using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using IW4.Game.Assets;
using IW4.Game.Assets.Physics;
using IW4.Formats.D3dbsp;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Editors.AssetReferences;
using IW4.Studio.Desktop.Editors.D3dbsp;
using IW4.Studio.Desktop.Editors.Font;
using IW4.Studio.Desktop.Editors.Gsc;
using IW4.Studio.Desktop.Editors.Menu;
using IW4.Studio.Desktop.Editors.Shader;
using IW4.Studio.Desktop.Editors.Sound;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Desktop.Workbench.Docking;
using IW4.Studio.Desktop.Workbench.Navigation;
using IW4.Studio.Desktop.Workbench.Selection;
using IW4.Studio.Desktop.Workbench.Tools;
using IW4.Studio.Desktop.Workbench.Tools.AssetDependencies;
using IW4.Studio.Desktop.Workbench.Tools.AssetPool;
using IW4.Studio.Desktop.Workbench.Tools.ConsoleOutput;
using IW4.Studio.Desktop.Workbench.Tools.Diagnostics;
using IW4.Studio.Desktop.Workbench.Tools.DependencyGraph;
using IW4.Studio.Desktop.Workbench.Tools.FastFileAssets;
using IW4.Studio.Desktop.Workbench.Tools.FastFileDetails;
using IW4.Studio.Desktop.Workbench.Tools.GscFindings;
using IW4.Studio.Desktop.Workbench.Tools.GscUsages;
using IW4.Studio.Desktop.Workbench.Tools.ImageFilePak;
using IW4.Studio.Desktop.Workbench.Tools.MapRender;
using IW4.Studio.Desktop.Workbench.Tools.PackFilePak;
using IW4.Studio.Desktop.Workbench.Tools.Properties;
using IW4.Studio.Desktop.Workbench.Tools.ZoneDetails;
using IW4.Studio.Documents;
using IW4.Studio.Documents.AssetReferences;
using IW4.Studio.Documents.MenuEditing;
using IW4.Studio.Desktop.Gsc;
using IW4.Studio.Desktop.Rendering;

namespace IW4.Studio.Desktop.Workbench.Composition;

/// <summary>
/// Window-local composition root for the Studio workbench. The editor,
/// navigators, selection, tools, and dock controller remain independently
/// testable; this type only connects their public seams.
/// </summary>
public sealed partial class StudioWorkbenchViewModel : ObservableObject, IDisposable
{
    private readonly WorkbenchSelectionContext _selectionContext = new();
    private readonly WorkbenchAssetSelectionRouter _selectionRouter;
    private readonly GscSourceNavigationBroker _gscSourceNavigation;
    private readonly GscWorkbenchNavigator _gscWorkbenchNavigator;
    private readonly GscUsagesPresenter _gscUsagesPresenter;
    private readonly IReadOnlyDictionary<string, StudioToolRegistration> _registrationsById;
    private readonly WorkbenchEditorDiagnosticsBridge _editorDiagnosticsBridge;
    private int _loggedTargetWarnings;
    private readonly MenuEditingCoordinator _menuEditingCoordinator;
    private readonly MenuTextResourceResolver _menuTextResourceResolver;
    private IAssetEditorPropertiesRevealSource? _propertiesRevealSource;
    private readonly ObservableCollection<WorkbenchEditorTabViewModel> _openEditorTabs = [];
    private bool _hasOpenGscSource;
    private readonly Dictionary<WorkbenchEditorTabKey, WorkbenchEditorTabViewModel>
        _editorTabsByKey = [];
    private int _sourceDumpInProgress;
    private long? _memoryBudgetRevision;
    private string? _saveBlockedMessage;
    private string? _savedFastFilePath;
    private WorkbenchEditorTabViewModel? _selectedEditorTab;
    private bool _disposed;

    public StudioWorkbenchViewModel(FastFileWorkspace workspace)
    {
        Workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _savedFastFilePath = workspace.IsBlank ? null : workspace.SourcePath;
        OpenEditorTabs = new ReadOnlyObservableCollection<WorkbenchEditorTabViewModel>(
            _openEditorTabs);
        var constructionResources = new List<IDisposable>();
        try
        {
            var editingSession = new FastFileEditingSession(workspace);
            constructionResources.Add(editingSession);
            int editingSessionOwnerIndex = constructionResources.Count - 1;
            AssetAuthoringAdapterRegistry authoringRegistry =
                AssetAuthoringAdapterRegistry.CreateDefault();
            _menuEditingCoordinator = new MenuEditingCoordinator(
                editingSession,
                authoringRegistry);
            constructionResources.Add(_menuEditingCoordinator);
            var assetReferenceCatalog = new WorkspaceAssetReferenceCatalog(
                editingSession);
            var menuMaterialResolver = new MenuPreviewMaterialResolver(workspace);
            _menuTextResourceResolver = new MenuTextResourceResolver(
                editingSession);
            constructionResources.Add(_menuTextResourceResolver);
            var assetReferencePicker = new AssetReferencePickerService(
                assetReferenceCatalog,
                menuMaterialResolver);
            var gscWorkspace = new GscWorkspaceIndexService(editingSession);
            _gscSourceNavigation = new GscSourceNavigationBroker(gscWorkspace);
            GscUsages = new GscUsagesToolViewModel();
            _gscUsagesPresenter = new GscUsagesPresenter(
                GscUsages,
                _gscSourceNavigation);
            constructionResources.Add(_gscUsagesPresenter);
            LivePreview = new MapRenderToolViewModel(workspace);
            constructionResources.Add(LivePreview);
            AssetEditorViewRegistry editorViewRegistry =
                AssetEditorViewRegistry.CreateDefault(
                    gscWorkspace,
                    _gscSourceNavigation,
                    _gscUsagesPresenter,
                    assetReferencePicker,
                    workspace,
                    OpenPhysPreset,
                    OpenAssetReference,
                    ImportBlenderModelAsync,
                    OpenMapInRadiantAsync,
                    LivePreview.GetLaunchAction);
            editorViewRegistry.Register(new FontViewFactory(
                menuMaterialResolver));
            editorViewRegistry.Register(new MenuEditorViewFactory(
                _menuEditingCoordinator,
                assetReferencePicker,
                menuMaterialResolver,
                _menuTextResourceResolver));
            editorViewRegistry.Register(new MenuFileEditorViewFactory(
                _menuEditingCoordinator,
                editingSession,
                ApplyAssetPackageImport,
                assetReferencePicker,
                menuMaterialResolver,
                _menuTextResourceResolver));
            // A custom MP map can also live directly under maps/. The collision
            // asset identifies which editor operations apply to the shared rows.
            bool IsSinglePlayerMap(string? name) =>
                name is not null && name.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".d3dbsp", StringComparison.OrdinalIgnoreCase) && !name.AsSpan(5).Contains('/') &&
                editingSession.Document.Rows.Concat(workspace.AssetCatalog.DependencyEntries).Any(entry =>
                    entry.AssetType == XAssetType.ColMapSp &&
                    string.Equals(entry.OriginalName, name, StringComparison.OrdinalIgnoreCase));

            var mapViewFactory = new D3dbspViewFactory(
                OpenMapInRadiantAsync,
                LivePreview.GetLaunchAction,
                IsSinglePlayerMap);
            editorViewRegistry.Register(mapViewFactory, [XAssetType.ColMapSp, XAssetType.GameMapSp], IsSinglePlayerMap);
            editorViewRegistry.Register(mapViewFactory, D3dbspAssetTypeFacts.MultiplayerTypes,
                D3dbspAssetTypeFacts.IsD3dbspName);
            Editor = new EditorViewModel(
                workspace,
                editingSession,
                authoringRegistry,
                viewRegistry: editorViewRegistry);
            constructionResources[editingSessionOwnerIndex] = Editor;
            _selectionRouter = new WorkbenchAssetSelectionRouter(
                workspace.AssetCatalog,
                Editor.EditingSession.Document);
            Func<XAssetType, string?, bool> hasDesktopEditor =
                (assetType, assetName) =>
                    editorViewRegistry.TryGetFactory(
                        assetType,
                        assetName,
                        out _);

            AssetPool = AssetPoolNavigatorSnapshot.Capture(
                workspace,
                hasDesktopEditor);
            FastFileAssets = new FastFileAssetsNavigatorViewModel(
                Editor,
                _selectionContext,
                ApplyImportedAsset,
                ApplyAssetPackageImport,
                AssetPool);
            constructionResources.Add(FastFileAssets);
            _gscWorkbenchNavigator = new GscWorkbenchNavigator(
                workspace,
                FastFileAssets,
                Editor);
            ImageFilePak = new ImageFilePakToolViewModel(
                workspace,
                _selectionContext);
            constructionResources.Add(ImageFilePak);
            PackFilePak = new PackFilePakToolViewModel(
                workspace,
                _selectionContext);
            constructionResources.Add(PackFilePak);
            ConsoleOutput = new ConsoleOutputBuffer();
            Diagnostics = new DiagnosticsAggregator();
            constructionResources.Add(Diagnostics);
            GscFindings = new GscFindingsToolViewModel();
            _editorDiagnosticsBridge =
                new WorkbenchEditorDiagnosticsBridge(
                    Editor,
                    Diagnostics,
                    GscFindings,
                    _gscSourceNavigation);
            constructionResources.Add(_editorDiagnosticsBridge);
            Properties = new PropertiesToolViewModel(
                _selectionContext,
                ImageFilePak,
                PackFilePak);
            constructionResources.Add(Properties);
            FastFileDetails = new FastFileDetailsToolViewModel(
                editingSession,
                ShowStreamedImages);
            ZoneDetails = new ZoneDetailsToolViewModel(editingSession);
            DependencyGraph = new DependencyGraphToolViewModel(workspace);
            AssetDependencies = new AssetDependenciesToolViewModel(
                FastFileAssets.OpenCatalogEntry, editingSession, RefreshAssetDependencies);

            StudioToolContext toolContext = new(
                FastFileAssets,
                ImageFilePak,
                PackFilePak,
                ConsoleOutput,
                Diagnostics,
                GscFindings,
                GscUsages,
                LivePreview,
                Properties,
                FastFileDetails,
                ZoneDetails,
                DependencyGraph,
                AssetDependencies);
            var registrations = StudioToolRegistry.CreateDefault(toolContext);
            _registrationsById = registrations.ToDictionary(
                registration => registration.Descriptor.Id,
                StringComparer.Ordinal);
            DockLayout = new DockLayoutController(
                registrations.Select(registration => registration.Descriptor),
                new DockLayoutOptions(
                    new DockRegionSizeLimits(minimum: 220, maximum: 520, initial: 248),
                    new DockRegionSizeLimits(minimum: 140, maximum: 420, initial: 220),
                    new DockRegionSizeLimits(minimum: 260, maximum: 520, initial: 320)));

            FastFileAssets.ContentsRequested += FastFileAssets_ContentsRequested;
            FastFileAssets.AssetOpenedFromContents += FastFileAssets_AssetOpenedFromContents;
            FastFileAssets.PropertyChanged += ContentsSelectionChanged;
            FastFileAssets.LocalizeTable.PropertyChanged += PendingInputChanged;
            FastFileDetails.PropertyChanged += PendingInputChanged;
            ZoneDetails.PropertyChanged += PendingInputChanged;
            ShowPendingInputCommand = new ViewModelCommand(() => RevealPendingInput());
            editingSession.AppliedAssetsChanged += DependencyAssetsChanged;
            _selectionContext.SelectionChanged += SelectionContext_SelectionChanged;
            _gscSourceNavigation.NavigationRequested +=
                GscSourceNavigation_NavigationRequested;
            _gscSourceNavigation.EngineBuiltInNavigationRequested +=
                GscSourceNavigation_EngineBuiltInNavigationRequested;
            _gscUsagesPresenter.PresentationRequested +=
                GscUsagesPresenter_PresentationRequested;
            _editorDiagnosticsBridge.GscFindingsPresented +=
                EditorDiagnosticsBridge_GscFindingsPresented;
            Editor.PropertyChanged += Editor_PropertyChanged;
            Editor.EditingSession.TargetRowsChanged += EditingSession_TargetRowsChanged;
            foreach (DockRegionState region in DockLayout.State.Regions)
                region.PropertyChanged += DockRegion_PropertyChanged;
            ((INotifyCollectionChanged)DockLayout.State.Bottom.Tools).CollectionChanged += BottomTools_CollectionChanged;

            AppendInitialOutput();
            foreach (WorkspaceZone zone in Workspace.LoadedZones)
            {
                int count = LogLoadWarnings(zone.LoadResult, 0);
                if (zone.IsTarget)
                    _loggedTargetWarnings = count;
            }
            Diagnostics.ReplaceBySource(
                "Workspace",
                [
                    new WorkbenchDiagnostic(
                        "catalog-ready",
                        WorkbenchDiagnosticSeverity.Information,
                        "Workspace",
                        $"Workspace catalog loaded with {Editor.CatalogEntries.Count:N0} entries.")
                ]);
        }
        catch
        {
            for (int index = constructionResources.Count - 1; index >= 0; index--)
            {
                try
                {
                    constructionResources[index].Dispose();
                }
                catch
                {
                    // Construction must report its original failure.
                }
            }

            throw;
        }
    }

    public event EventHandler? LivePreviewRequested
    {
        add => LivePreview.LaunchRequested += value;
        remove => LivePreview.LaunchRequested -= value;
    }

    public event EventHandler<GscEngineBuiltInNavigationRequestedEventArgs>?
        EngineBuiltInReferenceRequested;

    public event EventHandler<WorkbenchEditorTabsCloseRequestedEventArgs>?
        EditorTabsCloseRequested;

    public FastFileWorkspace Workspace { get; }

    public ReadOnlyObservableCollection<WorkbenchEditorTabViewModel>
        OpenEditorTabs { get; }

    public WorkbenchEditorTabViewModel? SelectedEditorTab
    {
        get => _selectedEditorTab;
        set
        {
            if (value is not null &&
                !ReferenceEquals(_selectedEditorTab, value))
            {
                ActivateEditorTab(value);
            }
        }
    }

    public WeaponEditorViewModel? SelectedWeaponEditor =>
        SelectedEditorTab?.CatalogEditor?.HostedViewModel as
            WeaponEditorViewModel;

    public bool HasSelectedWeaponEditor => SelectedWeaponEditor is not null;

    public EditorViewModel Editor { get; }

    public FastFileAssetsNavigatorViewModel FastFileAssets { get; }

    public AssetPoolNavigatorSnapshot AssetPool { get; }

    public ImageFilePakToolViewModel ImageFilePak { get; }

    public PackFilePakToolViewModel PackFilePak { get; }

    public ConsoleOutputBuffer ConsoleOutput { get; }

    public DiagnosticsAggregator Diagnostics { get; }

    public GscFindingsToolViewModel GscFindings { get; }

    public GscUsagesToolViewModel GscUsages { get; }

    public MapRenderToolViewModel LivePreview { get; }

    public PropertiesToolViewModel Properties { get; }

    public FastFileDetailsToolViewModel FastFileDetails { get; }

    public ZoneDetailsToolViewModel ZoneDetails { get; }

    public DependencyGraphToolViewModel DependencyGraph { get; }

    public AssetDependenciesToolViewModel AssetDependencies { get; }

    public DockLayoutController DockLayout { get; }

    public IReadOnlyList<DockToolState> BottomTools => _hasOpenGscSource
        ? DockLayout.State.Bottom.Tools
        : DockLayout.State.Bottom.Tools.Where(tool => !IsGscTool(tool.Id)).ToArray();

    private static bool IsGscTool(string? toolId) =>
        toolId is StudioToolIds.GscFindings or StudioToolIds.GscUsages;

    private void BottomTools_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!_hasOpenGscSource)
            OnPropertyChanged(nameof(BottomTools));
    }

    private void UpdateGscToolVisibility()
    {
        bool hasSource = _openEditorTabs.Any(tab =>
            tab.CatalogEditor?.HostedViewModel is RawFileEditorViewModel { IsGscSource: true });
        if (hasSource == _hasOpenGscSource)
            return;

        _hasOpenGscSource = hasSource;
        if (!hasSource && IsGscTool(DockLayout.State.Bottom.ActiveToolId))
            ActivateTool(StudioToolIds.ConsoleOutput);
        OnPropertyChanged(nameof(BottomTools));
    }

    public Control? ActiveLeftContent => ContentFor(DockLayout.State.Left.ActiveToolId);

    public Control? ActiveBottomContent => ContentFor(DockLayout.State.Bottom.ActiveToolId);

    public Control? ActiveRightContent => ContentFor(DockLayout.State.Right.ActiveToolId);

    public bool HasSelection => SelectedEditorTab is not null;

    public bool HasNoSelection => !HasSelection;

    public bool HasEditorFallback =>
        HasSelection && !HasSelectedHostedView;

    public Control? SelectedHostedView =>
        SelectedEditorTab?.HostedView;

    public bool HasSelectedHostedView => SelectedHostedView is not null;

    public Control? SelectedScrollableHostedView =>
        SelectedEditorTab is { UsesWorkbenchScrollViewer: true }
            ? SelectedHostedView
            : null;

    public bool HasSelectedScrollableHostedView =>
        SelectedScrollableHostedView is not null;

    public Control? SelectedFullHeightHostedView =>
        SelectedEditorTab is { UsesWorkbenchScrollViewer: false }
            ? SelectedHostedView
            : null;

    public bool HasSelectedFullHeightHostedView =>
        SelectedFullHeightHostedView is not null;

    public string SelectedName =>
        SelectedEditorTab?.Title ?? string.Empty;

    public string SelectedKind =>
        SelectedEditorTab?.Kind ?? string.Empty;

    public string SelectedProviderZone =>
        SelectedEditorTab?.ProviderZone ?? string.Empty;

    public string EditorFallbackHeading =>
        SelectedEditorTab?.Route is { IsResolved: false }
            ? "Asset unavailable"
            : "No editor available";

    public string EditorFallbackMessage =>
        !string.IsNullOrWhiteSpace(SelectedEditorTab?.Route?.UnavailableReason)
            ? SelectedEditorTab!.Route!.UnavailableReason!
            : "View asset details in Properties.";

    public string TargetFileName => Editor.TargetFileName;

    public string TargetPath => Editor.TargetPath;

    public string ModeName => Editor.ModeName;

    public string CatalogCountText => $"{Editor.CatalogEntries.Count:N0} catalog entries";

    public bool CanDumpSourceAssets =>
        !_disposed && Volatile.Read(ref _sourceDumpInProgress) == 0;

    public WorkbenchActivityStatusViewModel ActivityStatus { get; } = new();

    public DockActivationResult ActivateTool(string toolId)
    {
        if (!_hasOpenGscSource && IsGscTool(toolId))
            return DockActivationResult.ToolHidden;

        DockActivationResult result = DockLayout.ActivateTool(toolId);
        switch (result)
        {
            case DockActivationResult.Opened:
            case DockActivationResult.Switched:
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Debug,
                    "Workbench",
                    $"Opened {_registrationsById[toolId].Descriptor.Title}.");
                if (toolId == StudioToolIds.FastFileAssets)
                    ShowContents();
                break;
            case DockActivationResult.Collapsed:
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Debug,
                    "Workbench",
                    $"Collapsed {_registrationsById[toolId].Descriptor.Title}.");
                break;
        }

        return result;
    }

    private void FastFileAssets_ContentsRequested(object? sender, EventArgs e) => ShowContents();

    private void FastFileAssets_AssetOpenedFromContents(object? sender, WorkbenchAssetSelection selection)
    {
        if (SelectedEditorTab is { HostedView: not null } tab && Equals(tab.Selection, selection))
        {
            CollapseRegion(DockRegion.Left);
            CollapseRegion(DockRegion.Right);
        }
    }

    internal void ShowContents()
    {
        if (SelectedEditorTab is null)
            return;

        SetSelectedEditorTab(null);
        Editor.DeactivateSelection();
        if (_selectionContext.Current is { } selection)
            _selectionContext.Clear(selection.Source);
        else
            NotifyCenterSelectionChanged();
    }

    private void ShowStreamedImages()
    {
        if (DockLayout.State.FindTool(StudioToolIds.ImageFilePak) is { IsActive: false })
            _ = ActivateTool(StudioToolIds.ImageFilePak);
    }

    public bool CollapseRegion(DockRegion region) =>
        DockLayout.CollapseRegion(region);

    public DockMoveResult MoveTool(
        string toolId,
        DockRegion region,
        int targetIndex) =>
        DockLayout.MoveTool(toolId, region, targetIndex);

    public ViewModelCommand ShowPendingInputCommand { get; }
    public string? SaveBlockedMessage => _saveBlockedMessage;
    public bool IsSaveBlocked => _saveBlockedMessage is not null;

    // Shader source is compiled during Save As. Other input requires an explicit Apply.
    private static bool BlocksSave(WorkbenchEditorTabViewModel tab) =>
        tab.IsDirty && tab.CatalogEditor?.HostedViewModel is not ShaderEditorViewModel;

    internal int PendingInputCount => _openEditorTabs.Count(BlocksSave) +
        FastFileAssets.LocalizeTable.PendingCount + (FastFileDetails.HasDraftChanges ? 1 : 0);

    internal bool RevealPendingInput()
    {
        WorkbenchEditorTabViewModel? tab = RefreshSaveBlocker();
        if (tab is not null)
            SelectedEditorTab = tab;
        else if (FastFileAssets.LocalizeTable is { HasPendingChanges: true, FirstPendingEntry: { } entry })
            FastFileAssets.OpenCatalogEntry(entry);
        else if (FastFileDetails.HasDraftChanges)
        {
            if (DockLayout.State.FindTool(StudioToolIds.FastFileDetails) is { IsActive: false })
                ActivateTool(StudioToolIds.FastFileDetails);
            if (_registrationsById[StudioToolIds.FastFileDetails].Content is TabControl inspector)
                inspector.SelectedIndex = 0;
        }
        return IsSaveBlocked;
    }

    private void PendingInputChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ZoneDetailsToolViewModel.ScriptStrings)
            or nameof(FastFileDetailsToolViewModel.HasDraftChanges))
            InvalidateMemoryBudget();
        if (IsSaveBlocked && args.PropertyName is (nameof(WorkbenchEditorTabViewModel.IsDirty)
            or nameof(LocalizeTableViewModel.PendingCount) or nameof(FastFileDetailsToolViewModel.HasDraftChanges)))
            RefreshSaveBlocker();
    }

    private WorkbenchEditorTabViewModel? RefreshSaveBlocker()
    {
        WorkbenchEditorTabViewModel? tab = _openEditorTabs.FirstOrDefault(BlocksSave);
        string? target = tab is not null ? $"{tab.Kind} '{tab.Title}'"
            : FastFileAssets.LocalizeTable.HasPendingChanges ? "Localize"
            : FastFileDetails.HasDraftChanges ? "Inspector - Fastfile" : null;
        string? message = target is null ? null : $"Save As blocked. Apply or discard changes in {target}.";
        if (SetProperty(ref _saveBlockedMessage, message, nameof(SaveBlockedMessage)))
            OnPropertyChanged(nameof(IsSaveBlocked));
        return tab;
    }

    public void RefreshAfterSave()
    {
        InvalidateMemoryBudget();
        Editor.RefreshAfterSave();
        FastFileDetails.RefreshAfterSave();
    }

    private WorkspaceAssetCatalogEntry ApplyImportedAsset(
        BaseAsset definition,
        TargetZoneRowIdentity? replaceRow)
    {
        WorkbenchEditorTabViewModel[] affectedTabs = replaceRow is { } identity
            ? _openEditorTabs.Where(tab =>
                tab.CatalogEditor?.Entry.Identity.TargetRowIdentity == identity).ToArray()
            : [];
        if (affectedTabs.Any(tab => tab.IsDirty))
        {
            throw new InvalidOperationException(
                "Apply or revert the asset's unapplied editor changes before replacing it.");
        }

        (WorkspaceAssetCatalogEntry entry, bool changed) = definition.SerializedAssetType is XAssetType.Menu or XAssetType.MenuFile
            ? _menuEditingCoordinator.ImportAssetSource(definition, replaceRow)
            : Editor.EditingSession.ImportAssetSource(definition, replaceRow);
        if (changed)
        {
            foreach (WorkbenchEditorTabViewModel tab in affectedTabs)
                CloseEditorTab(tab);
        }
        return entry;
    }

    private int ApplyAssetPackageImport(
        AssetPackageImportPreview preview,
        IReadOnlyDictionary<AssetKey, AssetPackageConflictChoice> choices)
    {
        HashSet<AssetKey> replacing = preview.Rows
            .Where(row => row.Status == AssetPackageStatus.Conflict &&
                row.Key is { } key && choices.TryGetValue(key, out AssetPackageConflictChoice choice) &&
                choice == AssetPackageConflictChoice.Replace)
            .Select(row => row.Key!.Value)
            .ToHashSet();
        WorkbenchEditorTabViewModel[] affectedTabs = _openEditorTabs.Where(tab =>
        {
            WorkspaceAssetCatalogEntry? entry = tab.CatalogEditor?.Entry.Entry;
            return entry is { TargetRowIdentity: not null, NormalizedName: { } name } && replacing.Contains(
                AssetKey.FromWireName(
                    CanonicalAssetFamily.FromSerializedType(entry.AssetType),
                    name));
        }).ToArray();
        if (affectedTabs.Any(tab => tab.IsDirty) || FastFileAssets.LocalizeTable.HasPendingReplacement(replacing))
        {
            throw new InvalidOperationException(
                "Apply or revert unapplied editor changes before replacing package assets.");
        }

        int changed = Editor.EditingSession.ImportAssetPackage(preview, choices);
        if (changed > 0)
        {
            foreach (WorkbenchEditorTabViewModel tab in affectedTabs)
                CloseEditorTab(tab);
        }
        return changed;
    }

    public void RequestCloseEditorTab(WorkbenchEditorTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!_openEditorTabs.Contains(tab))
            return;

        RequestCloseEditorTabs([tab]);
    }

    public void RequestCloseOtherEditorTabs(WorkbenchEditorTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!_openEditorTabs.Contains(tab))
            return;

        RequestCloseEditorTabs(
            _openEditorTabs
                .Where(candidate => !ReferenceEquals(candidate, tab))
                .ToArray());
    }

    public void RequestCloseAllEditorTabs() =>
        RequestCloseEditorTabs(_openEditorTabs.ToArray());

    internal bool CloseEditorTab(WorkbenchEditorTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        int closingIndex = _openEditorTabs.IndexOf(tab);
        if (closingIndex < 0)
            return false;

        bool wasSelected = ReferenceEquals(_selectedEditorTab, tab);
        WorkbenchAssetSelection closingSelection = tab.Selection;
        if (wasSelected)
        {
            _selectedEditorTab = null;
            OnPropertyChanged(nameof(SelectedEditorTab));
            NotifySelectedWeaponEditorChanged();
        }

        _editorTabsByKey.Remove(tab.Key);
        tab.PropertyChanged -= PendingInputChanged;
        _openEditorTabs.RemoveAt(closingIndex);
        if (IsSaveBlocked) RefreshSaveBlocker();
        UpdateGscToolVisibility();
        if (tab.CatalogEditor is { } catalogEditor)
            Editor.CloseEditor(catalogEditor);
        tab.Dispose();

        if (!wasSelected)
            return true;

        if (_openEditorTabs.Count != 0)
        {
            int replacementIndex = Math.Min(
                closingIndex,
                _openEditorTabs.Count - 1);
            ActivateEditorTab(_openEditorTabs[replacementIndex]);
            return true;
        }

        Editor.DeactivateSelection();
        if (Equals(_selectionContext.Current, closingSelection))
            _selectionContext.Clear(closingSelection.Source);
        NotifyCenterSelectionChanged();
        return true;
    }

    private void RequestCloseEditorTabs(WorkbenchEditorTabViewModel[] tabs)
    {
        if (tabs.Length == 0)
            return;

        EditorTabsCloseRequested?.Invoke(
            this,
            new WorkbenchEditorTabsCloseRequestedEventArgs(tabs));
    }

    private void ActivateEditorTab(WorkbenchEditorTabViewModel tab)
    {
        if (!_openEditorTabs.Contains(tab))
            return;

        _selectionContext.Select(tab.Selection);
    }

    private int LogLoadWarnings(LoadedXZone zone, int start)
    {
        int count = zone.Warnings.Count;
        for (int index = start; index < count; index++)
            ConsoleOutput.Append(ConsoleOutputLevel.Warning, "Fastfile Load",
                $"{zone.SourceName}: {zone.Warnings[index]}");
        return count;
    }

    public void LogSaveResult(SaveAsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Workspace.IsBlank)
            _loggedTargetWarnings = LogLoadWarnings(Workspace.LoadedZone, _loggedTargetWarnings);
        if (result.Succeeded)
        {
            _savedFastFilePath = result.DestinationPath;
            RefreshAssetDependencies();
        }
        ConsoleOutput.Append(
            result.Succeeded
                ? ConsoleOutputLevel.Information
                : result.Cancelled
                    ? ConsoleOutputLevel.Warning
                    : ConsoleOutputLevel.Error,
            "Save As",
            result.Succeeded
                ? "Fastfile saved successfully."
                : result.Cancelled
                    ? "Save As was cancelled."
                    : string.Join(
                        " ",
                        result.Diagnostics.DefaultIfEmpty(
                            "Save As was blocked.")));
    }

    private Task OpenMapInRadiantAsync(string assetName)
    {
        if (Editor.EditingSession.IsDirty || PendingInputCount != 0 || OpenEditorTabs.Any(tab => tab.IsDirty))
            throw new InvalidOperationException("Apply pending editor changes and save the fastfile before opening this map in Radiant.");
        if (_savedFastFilePath is not { } path || !Path.IsPathFullyQualified(path) ||
            !Path.GetExtension(path).Equals(".ff", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException("Save the fastfile as an accessible .ff before opening this map in Radiant.");

        return RadiantMapLauncher.OpenAsync(path, assetName);
    }

    private void InvalidateMemoryBudget()
    {
        if (_disposed || _memoryBudgetRevision is not long revision || revision == Editor.EditingSession.Revision)
            return;

        _memoryBudgetRevision = null;
        Diagnostics.ReplaceBySource(MemoryBudgetDiagnostics.Source, [new("stale", WorkbenchDiagnosticSeverity.Information,
            MemoryBudgetDiagnostics.Source, "The fastfile has changed. Use Tools > Validate Memory Budget to update the figures.")]);
    }

    internal async Task ValidateMemoryBudgetAsync()
    {
        if (_disposed) return;
        const string source = MemoryBudgetDiagnostics.Source;
        FastFileEditingSession session = Editor.EditingSession;
        long revision = session.Revision;
        _memoryBudgetRevision = revision;
        if (DockLayout.State.Bottom.ActiveToolId != StudioToolIds.Diagnostics)
            ActivateTool(StudioToolIds.Diagnostics);
        Diagnostics.ReplaceBySource(source,
            [new("progress", WorkbenchDiagnosticSeverity.Information, source, "Measuring applied changes")],
            insertFirst: true);
        try
        {
            XFile layout = await Task.Run(session.CaptureAppliedZoneLayout, session.CancellationToken);
            if (_disposed) return;
            InvalidateMemoryBudget();
            if (_memoryBudgetRevision is null) return;

            bool hasDrafts = PendingInputCount != 0 || _openEditorTabs.Any(tab => tab.IsDirty);
            Diagnostics.ReplaceBySource(source, MemoryBudgetDiagnostics.Describe(Workspace, layout, revision, hasDrafts));
        }
        catch (OperationCanceledException) when (_disposed || session.CancellationToken.IsCancellationRequested)
        {
            if (!_disposed) Diagnostics.ClearSource(source);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or NotSupportedException or ArgumentException or KeyNotFoundException or OverflowException)
        {
            InvalidateMemoryBudget();
            if (!_disposed && _memoryBudgetRevision is not null)
                Diagnostics.ReplaceBySource(source, [new("error", WorkbenchDiagnosticSeverity.Error,
                    source, $"Could not measure applied revision {revision:N0}. {error.Message}")]);
        }
    }

    public async Task DumpSourceAssetsAsync(string sourceDirectory)
    {
        if (_disposed ||
            Interlocked.CompareExchange(ref _sourceDumpInProgress, 1, 0) != 0)
        {
            return;
        }

        try
        {
            ActivityStatus.Begin("Dumping source assets...");
            OnPropertyChanged(nameof(CanDumpSourceAssets));
            if (DockLayout.State.Bottom.ActiveToolId != StudioToolIds.ConsoleOutput)
                _ = ActivateTool(StudioToolIds.ConsoleOutput);

            ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
            sourceDirectory = Path.GetFullPath(sourceDirectory);
            FastFileEditingSession session = Editor.EditingSession;
            CancellationToken cancellationToken = session.CancellationToken;
            SourceAssetDumpCapture capture = await Task.Run(() => session.CaptureSourceAssets(
                SourceAssetDumpOperation.SupportedAssetTypes), cancellationToken);
            if (_disposed) return;
            int supportedAssetCount = checked(capture.Targets.Definitions.Count + capture.Providers.Count);
            ConsoleOutput.Append(
                ConsoleOutputLevel.Information,
                "Source Dump",
                $"Dumping {supportedAssetCount:N0} supported assets and their dependencies from " +
                $"applied revision {capture.Targets.Revision:N0} to '{sourceDirectory}'.");

            SourceAssetDumpResult result = await Task.Run(
                () => SourceAssetDumpOperation.Execute(sourceDirectory, Workspace, capture, cancellationToken),
                cancellationToken);
            if (_disposed)
                return;

            foreach (SourceAssetDumpFailure failure in result.Failures)
            {
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Error,
                    "Source Dump",
                    $"{failure.AssetType} '{failure.AssetName}': {failure.Message}");
            }

            if (result.UnavailableSupportedAssetCount != 0)
            {
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Warning,
                    "Source Dump",
                    $"Skipped {result.UnavailableSupportedAssetCount:N0} supported target " +
                    "assets because their definitions are unavailable. Open the fastfile with its required dependencies and dump again.");
            }
            if (result.UnsupportedAssetCount != 0)
            {
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Information,
                    "Source Dump",
                    $"Skipped {result.UnsupportedAssetCount:N0} target assets whose source " +
                    "formats are not implemented yet.");
            }

            bool incomplete = result.Failures.Count != 0 ||
                result.UnavailableSupportedAssetCount != 0;
            ConsoleOutput.Append(
                result.Failures.Count != 0
                    ? ConsoleOutputLevel.Error
                    : result.UnavailableSupportedAssetCount != 0
                        ? ConsoleOutputLevel.Warning
                        : ConsoleOutputLevel.Information,
                "Source Dump",
                (incomplete ? "Source dump incomplete. " : "Source dump complete for supported assets. ") +
                $"Dumped {result.DumpedAssetCount:N0} assets to " +
                $"{result.DumpedFileCount:N0} files from revision {result.Revision:N0}; " +
                $"{result.Failures.Count:N0} failed.");
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Warning,
                    "Source Dump",
                    "Source dumping was cancelled.");
            }
        }
        catch (Exception exception)
        {
            if (!_disposed)
            {
                ConsoleOutput.Append(
                    ConsoleOutputLevel.Error,
                    "Source Dump",
                    $"Source dumping failed before all assets could be processed: {exception.Message}");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _sourceDumpInProgress, 0);
            ActivityStatus.Clear();
            if (!_disposed)
                OnPropertyChanged(nameof(CanDumpSourceAssets));
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        FastFileAssets.ContentsRequested -= FastFileAssets_ContentsRequested;
        FastFileAssets.AssetOpenedFromContents -= FastFileAssets_AssetOpenedFromContents;
        FastFileAssets.PropertyChanged -= ContentsSelectionChanged;
        FastFileAssets.LocalizeTable.PropertyChanged -= PendingInputChanged;
        FastFileDetails.PropertyChanged -= PendingInputChanged;
        ZoneDetails.PropertyChanged -= PendingInputChanged;
        Editor.EditingSession.AppliedAssetsChanged -= DependencyAssetsChanged;
        CancelDependencyBuild();
        _dependencyIndex = null;
        _selectionContext.SelectionChanged -= SelectionContext_SelectionChanged;
        _gscSourceNavigation.NavigationRequested -=
            GscSourceNavigation_NavigationRequested;
        _gscSourceNavigation.EngineBuiltInNavigationRequested -=
            GscSourceNavigation_EngineBuiltInNavigationRequested;
        _gscUsagesPresenter.PresentationRequested -=
            GscUsagesPresenter_PresentationRequested;
        _editorDiagnosticsBridge.GscFindingsPresented -=
            EditorDiagnosticsBridge_GscFindingsPresented;
        Editor.PropertyChanged -= Editor_PropertyChanged;
        Editor.EditingSession.TargetRowsChanged -= EditingSession_TargetRowsChanged;
        foreach (DockRegionState region in DockLayout.State.Regions)
            region.PropertyChanged -= DockRegion_PropertyChanged;
        ((INotifyCollectionChanged)DockLayout.State.Bottom.Tools).CollectionChanged -= BottomTools_CollectionChanged;
        _editorDiagnosticsBridge.Dispose();
        _gscUsagesPresenter.Dispose();
        FastFileAssets.Dispose();
        ImageFilePak.Dispose();
        PackFilePak.Dispose();
        LivePreview.Dispose();
        SetPropertiesRevealSource(null);
        Properties.Dispose();
        Diagnostics.Dispose();
        foreach (WorkbenchEditorTabViewModel tab in _openEditorTabs)
        {
            tab.PropertyChanged -= PendingInputChanged;
            tab.Dispose();
        }
        _openEditorTabs.Clear();
        _editorTabsByKey.Clear();
        _menuEditingCoordinator.Dispose();
        _menuTextResourceResolver.Dispose();
        Editor.Dispose();
    }

    private Control? ContentFor(string? toolId)
    {
        if (toolId is null ||
            !_registrationsById.TryGetValue(toolId, out StudioToolRegistration? registration))
            return null;

        if (toolId == StudioToolIds.ImageFilePak)
            _ = ImageFilePak.EnsureCapturedAsync();
        else if (toolId == StudioToolIds.PackFilePak)
            _ = PackFilePak.EnsureCapturedAsync();
        else if (toolId == StudioToolIds.LivePreview)
            LivePreview.EnsureLevelBriefingPreview();
        return registration.Content;
    }

    private void EditorDiagnosticsBridge_GscFindingsPresented(
        object? sender,
        EventArgs args)
    {
        if (!_disposed &&
            DockLayout.State.Bottom.ActiveToolId != StudioToolIds.GscFindings)
        {
            _ = ActivateTool(StudioToolIds.GscFindings);
        }
    }

    private void GscUsagesPresenter_PresentationRequested(
        object? sender,
        EventArgs args)
    {
        if (!_disposed &&
            DockLayout.State.Bottom.ActiveToolId != StudioToolIds.GscUsages)
        {
            _ = ActivateTool(StudioToolIds.GscUsages);
        }
    }

    private void GscSourceNavigation_NavigationRequested(
        object? sender,
        GscSourceNavigationRequestedEventArgs args)
    {
        if (_disposed)
        {
            args.FailureReason = "the workbench is no longer available.";
            return;
        }

        string? failureReason = _gscWorkbenchNavigator.NavigateTo(
            args.Location,
            args.Snapshot);
        args.FailureReason = failureReason;
        if (failureReason is not null)
        {
            ConsoleOutput.Append(
                ConsoleOutputLevel.Warning,
                "GSC navigation",
                $"Could not navigate to '{args.Location.Path}': {failureReason}");
        }
    }

    private void GscSourceNavigation_EngineBuiltInNavigationRequested(
        object? sender,
        GscEngineBuiltInNavigationRequestedEventArgs args)
    {
        if (!_disposed)
            EngineBuiltInReferenceRequested?.Invoke(this, args);
    }

    private void AppendInitialOutput()
    {
        ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "IW4 Studio",
            $"Workspace: {TargetPath}");
        ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "Catalog",
            $"Indexed {Editor.CatalogEntries.Count:N0} catalog entries.");
        ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "Catalog",
            $"Indexed {Editor.EditingSession.Document.Rows.Count:N0} target rows.");
        ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "Asset Pool",
            $"Captured {AssetPool.Count:N0} runtime slots at revision {AssetPool.Revision:N0}.");
        ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "Workspace",
            "Workspace catalog loaded.");
    }

    private void SelectionContext_SelectionChanged(
        object? sender,
        WorkbenchSelectionChangedEventArgs args)
    {
        WorkbenchAssetSelection? selection = args.Current;
        if (selection is null)
        {
            NotifyCenterSelectionChanged();
            return;
        }

        if (FastFileAssets.TryRevealLocalize(selection))
            return;

        WorkbenchAssetSelectionRoute? route =
            selection.Source is
                WorkbenchAssetSelectionSource.ImageFilePak or
                WorkbenchAssetSelectionSource.PackFilePak
                ? null
                : _selectionRouter.Resolve(selection);
        AssetEditorHostViewModel? catalogEditor = null;

        if (route is
            {
                CatalogEntry: { } entry,
                OpensCatalogEditor: true
            })
        {
            AssetExplorerItemIdentity identity =
                AssetExplorerItemIdentity.From(entry);
            if (selection.Source == WorkbenchAssetSelectionSource.AssetPool)
            {
                if (TryResolvePoolDefinition(
                        selection,
                        out BaseAsset? definition,
                        out string unavailableReason) &&
                    definition is not null)
                {
                    catalogEditor = selection.Access == WorkspaceAssetAccess.Editable
                        ? Editor.SelectEntry(identity)
                        : Editor.SelectReadOnlyEntry(identity, definition);
                }
                else
                {
                    route = route with
                    {
                        OpensCatalogEditor = false,
                        UnavailableReason = unavailableReason
                    };
                    Editor.DeactivateSelection();
                }
            }
            else
            {
                catalogEditor = Editor.SelectEntry(identity);
            }
        }
        else
        {
            Editor.DeactivateSelection();
        }

        WorkbenchEditorTabKey key =
            WorkbenchEditorTabKey.Create(selection, route);
        if (!_editorTabsByKey.TryGetValue(
                key,
                out WorkbenchEditorTabViewModel? tab))
        {
            Control? standaloneView = null;
            ImageFilePakEntryViewModel? streamedImage = null;
            PackFilePakEntryViewModel? streamedSound = null;
            IDisposable? ownedContent = null;
            if (selection.Identity.StreamedImageIdentity is not null)
            {
                streamedImage = ImageFilePak.RequireEntry(selection.Identity);
                var preview = new ImageFilePakPreviewViewModel(streamedImage);
                standaloneView = new ImageFilePakPreviewView
                {
                    DataContext = preview
                };
                ownedContent = preview;
            }
            else if (selection.Identity.StreamedSoundIdentity is not null)
            {
                streamedSound = PackFilePak.RequireEntry(selection.Identity);
                SoundPreviewViewModel preview = streamedSound.CreatePreview();
                standaloneView = new SoundPreviewView
                {
                    DataContext = preview
                };
                ownedContent = preview;
            }

            tab = new WorkbenchEditorTabViewModel(
                key,
                selection,
                route,
                catalogEditor,
                standaloneView,
                streamedImage,
                streamedSound,
                ownedContent,
                standaloneUsesWorkbenchScrollViewer:
                    streamedSound is null);
            _editorTabsByKey.Add(key, tab);
            tab.PropertyChanged += PendingInputChanged;
            _openEditorTabs.Add(tab);
        }
        else
        {
            AssetEditorHostViewModel? previousEditor = tab.CatalogEditor;
            tab.UpdateSelection(selection, route, catalogEditor);
            if (previousEditor is not null &&
                !ReferenceEquals(previousEditor, catalogEditor))
            {
                Editor.CloseEditor(previousEditor);
            }
        }

        UpdateGscToolVisibility();
        SetSelectedEditorTab(tab);

        if (selection.Source == WorkbenchAssetSelectionSource.ImageFilePak)
        {
            ConsoleOutput.Append(
                ConsoleOutputLevel.Information,
                "Imagefile.pak",
                $"Selected streamed image '{selection.DisplayName}'.");
        }
        else if (selection.Source == WorkbenchAssetSelectionSource.PackFilePak)
        {
            ConsoleOutput.Append(
                ConsoleOutputLevel.Information,
                "Packfile.pak",
                $"Selected packed sound '{selection.DisplayName}'.");
        }
        else if (route?.OpensCatalogEditor == true)
        {
            ConsoleOutput.Append(
                ConsoleOutputLevel.Information,
                selection.Source == WorkbenchAssetSelectionSource.AssetPool
                    ? "Asset Pool"
                    : "Fastfile Assets",
                $"Selected {selection.AssetType} '{selection.DisplayName}'.");
        }
        else
        {
            ConsoleOutput.Append(
                ConsoleOutputLevel.Warning,
                "Workbench",
                route?.UnavailableReason ??
                $"Could not resolve {selection.AssetType} '{selection.DisplayName}' into the workspace catalog.");
        }

        NotifyCenterSelectionChanged();
    }

    private void OpenAssetReference(XAssetType type, string name)
    {
        var target = FastFileAssets.AllRows.FirstOrDefault(row => row.AssetType == type &&
            row.Origin == WorkspaceAssetOrigin.TargetOwnedDefinition &&
            string.Equals(row.NormalizedName, name, StringComparison.OrdinalIgnoreCase));
        if (target is not null)
        {
            FastFileAssets.SelectedRow = target;
            return;
        }

        var slot = AssetPool.Rows.FirstOrDefault(row => row.AssetType == type &&
            !row.IsReferencePlaceholder &&
            string.Equals(row.NormalizedName, name, StringComparison.OrdinalIgnoreCase));
        if (slot is not null)
            _selectionContext.Select(slot.ToSelection());
        else
            ConsoleOutput.Append(ConsoleOutputLevel.Warning, "Asset Pool",
                $"The workspace has no loaded {type} definition for '{name}'.");
    }

    private Task ImportBlenderModelAsync(Window owner) =>
        ImportBlenderModelDialogWindow.ShowImportAsync(owner, FastFileAssets);

    private void OpenPhysPreset(PhysPresetAsset preset)
    {
        if (preset.RuntimeAddress?.AssetPoolAddress is { } address &&
            Workspace.LoadedZone.Context.AssetPool.TryGetSlot(address, out var slot) && slot is not null &&
            ReferenceEquals(slot.ActiveProvider.Asset, preset) &&
            AssetPool.Rows.FirstOrDefault(row => row.Address == address &&
                row.ActiveProviderId == slot.ActiveProvider.Id) is { } row)
        {
            _selectionContext.Select(row.ToSelection());
            return;
        }

        ConsoleOutput.Append(ConsoleOutputLevel.Warning, "Asset Pool",
            $"The referenced PhysPreset '{preset.Name}' is no longer the active pool definition.");
    }

    private bool TryResolvePoolDefinition(
        WorkbenchAssetSelection selection,
        out BaseAsset? definition,
        out string unavailableReason)
    {
        definition = null;
        if (selection.Identity.AssetPoolAddress is not { } address ||
            selection.ProviderId is not { IsNone: false } expectedProvider)
        {
            unavailableReason =
                "The runtime selection does not identify an active asset-pool provider.";
            return false;
        }

        XAssetPool pool = Workspace.LoadedZone.Context.AssetPool;
        if (!pool.TryGetSlot(address, out XAssetSlot? slot) || slot is null)
        {
            unavailableReason =
                "The selected runtime asset-pool slot is no longer available.";
            return false;
        }
        if (slot.AssetType != selection.AssetType ||
            slot.ActiveProvider.Id != expectedProvider)
        {
            unavailableReason =
                "The selected runtime asset changed after the asset-pool browser was populated.";
            return false;
        }
        if (slot.ActiveProvider.IsReferencePlaceholder)
        {
            unavailableReason =
                "The selected runtime asset is an unresolved reference placeholder.";
            return false;
        }

        definition = slot.CanonicalAsset;
        unavailableReason = string.Empty;
        return true;
    }

    private void SetSelectedEditorTab(WorkbenchEditorTabViewModel? tab)
    {
        if (ReferenceEquals(_selectedEditorTab, tab))
            return;

        _selectedEditorTab = tab;
        OnPropertyChanged(nameof(SelectedEditorTab));
        NotifySelectedWeaponEditorChanged();
    }

    private void NotifySelectedWeaponEditorChanged()
    {
        OnPropertyChanged(nameof(SelectedWeaponEditor));
        OnPropertyChanged(nameof(HasSelectedWeaponEditor));
    }

    private void Editor_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(EditorViewModel.SelectedEditorHost))
        {
            if (ReferenceEquals(
                    SelectedEditorTab?.CatalogEditor,
                    Editor.SelectedEditorHost))
            {
                NotifyCenterSelectionChanged();
            }
        }
        else if (args.PropertyName == nameof(EditorViewModel.CatalogEntries))
        {
            OnPropertyChanged(nameof(CatalogCountText));
        }
    }

    private void EditingSession_TargetRowsChanged(
        object? sender,
        EventArgs args)
    {
        if (_disposed)
            return;

        HashSet<TargetZoneRowIdentity> liveRows = Editor.EditingSession.Document.Rows
            .Select(entry => entry.TargetRowIdentity ??
                throw new InvalidDataException(
                    "A live authoring row has no stable target-row identity."))
            .ToHashSet();
        WorkbenchEditorTabViewModel[] removedRowTabs = _openEditorTabs
            .Where(tab =>
                IsRemovedTargetRow(
                    tab.Selection.Identity.TargetRowIdentity,
                    liveRows) ||
                IsRemovedTargetRow(
                    tab.CatalogEditor?.Entry.Identity.TargetRowIdentity,
                    liveRows))
            .ToArray();
        foreach (WorkbenchEditorTabViewModel tab in removedRowTabs)
            CloseEditorTab(tab);

        ReanchorSelectedCatalogTab();
        DependencyAssetsChanged(sender, args);
    }

    private void ReanchorSelectedCatalogTab()
    {
        WorkbenchEditorTabViewModel? tab = SelectedEditorTab;
        AssetEditorHostViewModel? currentHost = Editor.SelectedEditorHost;
        AssetEditorHostViewModel? tabHost = tab?.CatalogEditor;
        if (tab is null || currentHost is null || tabHost is null ||
            ReferenceEquals(currentHost, tabHost))
            return;

        if (tabHost.Entry.Identity == currentHost.Entry.Identity)
        {
            tab.UpdateSelection(tab.Selection, tab.Route, currentHost);
            NotifySelectedWeaponEditorChanged();
            NotifyCenterSelectionChanged();
            return;
        }

        if (!RepresentsSameD3dbspGroup(tabHost.Entry, currentHost.Entry) ||
            currentHost.Entry.Identity.TargetRowIdentity is not { } targetIdentity)
        {
            return;
        }

        AssetExplorerEntryViewModel? targetRow = FastFileAssets.AllRows
            .SingleOrDefault(row => row.Identity.TargetRowIdentity == targetIdentity);
        if (targetRow is not null)
            FastFileAssets.SelectedRow = targetRow;
    }

    private static bool RepresentsSameD3dbspGroup(
        AssetExplorerEntryViewModel left,
        AssetExplorerEntryViewModel right) =>
        D3dbspAssetTypeFacts.IsMapGroupType(left.AssetType) &&
        D3dbspAssetTypeFacts.IsMapGroupType(right.AssetType) &&
        D3dbspAssetTypeFacts.IsD3dbspName(left.Name) &&
        D3dbspAssetTypeFacts.IsD3dbspName(right.Name) &&
        string.Equals(
            left.NormalizedName,
            right.NormalizedName,
            StringComparison.Ordinal);

    private bool IsRemovedTargetRow(
        TargetZoneRowIdentity? identity,
        IReadOnlySet<TargetZoneRowIdentity> liveRows) =>
        identity is { } targetIdentity &&
        targetIdentity.DocumentId == Editor.EditingSession.Document.DocumentId &&
        !liveRows.Contains(targetIdentity);

    private void NotifyCenterSelectionChanged()
    {
        RefreshAssetDependencies();
        Properties.SetDocumentSelection(
            SelectedEditorTab?.Selection,
            SelectedEditorTab?.StreamedImage,
            SelectedEditorTab?.StreamedSound);
        Properties.SetEditorSource(
            SelectedEditorTab?.CatalogEditor?.HostedViewModel ??
            SelectedEditorTab?.StandaloneView?.DataContext);
        SetPropertiesRevealSource(
            SelectedEditorTab?.CatalogEditor?.HostedViewModel as
            IAssetEditorPropertiesRevealSource);
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        OnPropertyChanged(nameof(HasEditorFallback));
        OnPropertyChanged(nameof(SelectedHostedView));
        OnPropertyChanged(nameof(HasSelectedHostedView));
        OnPropertyChanged(nameof(SelectedScrollableHostedView));
        OnPropertyChanged(nameof(HasSelectedScrollableHostedView));
        OnPropertyChanged(nameof(SelectedFullHeightHostedView));
        OnPropertyChanged(nameof(HasSelectedFullHeightHostedView));
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(SelectedKind));
        OnPropertyChanged(nameof(SelectedProviderZone));
        OnPropertyChanged(nameof(EditorFallbackHeading));
        OnPropertyChanged(nameof(EditorFallbackMessage));
    }

    private void SetPropertiesRevealSource(
        IAssetEditorPropertiesRevealSource? source)
    {
        if (ReferenceEquals(_propertiesRevealSource, source))
            return;

        if (_propertiesRevealSource is not null)
        {
            _propertiesRevealSource.PropertiesRevealRequested -=
                PropertiesRevealSource_PropertiesRevealRequested;
        }

        _propertiesRevealSource = source;
        if (_propertiesRevealSource is not null)
        {
            _propertiesRevealSource.PropertiesRevealRequested +=
                PropertiesRevealSource_PropertiesRevealRequested;
        }
    }

    private void PropertiesRevealSource_PropertiesRevealRequested(
        object? sender,
        EventArgs e)
    {
        if (_disposed ||
            !ReferenceEquals(sender, _propertiesRevealSource) ||
            DockLayout.State.Right.ActiveToolId == StudioToolIds.Properties)
        {
            return;
        }

        _ = ActivateTool(StudioToolIds.Properties);
    }

    private void DockRegion_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (sender is not DockRegionState region ||
            args.PropertyName != nameof(DockRegionState.ActiveToolId))
            return;

        if (region.Region == DockRegion.Right)
            RefreshAssetDependencies();

        OnPropertyChanged(region.Region switch
        {
            DockRegion.Left => nameof(ActiveLeftContent),
            DockRegion.Bottom => nameof(ActiveBottomContent),
            DockRegion.Right => nameof(ActiveRightContent),
            _ => throw new ArgumentOutOfRangeException()
        });
    }
}
