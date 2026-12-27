using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Numerics;
using System.Globalization;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Viewports.Camera;
using IW4.Radiant.Desktop.Viewports.Orthographic;
using IW4.Radiant.Desktop.Rendering;

namespace IW4.Radiant.Desktop.Views;

public partial class ViewportWorkspace : UserControl
{
    private readonly (Control View, Border Panel)[] _views;
    private Control _activeView;
    private OrthoViewport _activeGrid;
    private EditorDialogs? _dialogs;
    private Action? _finishGestures;
    private bool _fourViews, _maximized, _materialsVisible = true;
    private WorkspacePreset _preset;
    private readonly Dictionary<WorkspacePreset, bool> _viewCounts = new()
    {
        [WorkspacePreset.Simple] = false,
        [WorkspacePreset.Cod4Style] = true,
        [WorkspacePreset.Advanced] = true
    };
    private bool ClassicLayout => _preset == WorkspacePreset.Cod4Style && _fourViews;
    private bool SimpleLayout => _preset == WorkspacePreset.Simple;
    private GridLength[] _simpleColumns = [new(1, GridUnitType.Star), new(5), new(2.2, GridUnitType.Star)];
    private GridLength[] _simpleRows = [new(1, GridUnitType.Star), new(5), new(235)];
    private GridLength _inspectorWidth = new(280);
    private bool _inspectorVisible = true;
    private GridLength[] _classicColumns = [new(1, GridUnitType.Star), new(5), new(2, GridUnitType.Star)];
    private GridLength[] _classicRows = [new(1, GridUnitType.Star), new(5), new(1, GridUnitType.Star), new(5), new(1, GridUnitType.Star)];
    private bool _updatingFilm;
    private bool _updatingFog;
    private bool _editingFog;
    private EditorSession? _fogSession;
    private MapEntity? _fogSourceWorld;
    private (string? Color, string? Start, string? Half, string? Opacity) _fogSourceKeys;
    private MapFogProperties? _authoredFog;
    private string? _fogSourceError;
    private bool _compiledPreviewVisible;
    private CameraMaterialMode? _materialModeBeforeRecovery;
    private bool _updatingCameraControls;
    private string? _walkError;
    private string? _glassShatterError;
    private Control? _activeBeforeCompiledPreview;
    private GridLength[] _twoColumns = [new(1, GridUnitType.Star), new(5), new(1.2, GridUnitType.Star)];
    private GridLength[] _fourColumns = [new(1, GridUnitType.Star), new(5), new(1, GridUnitType.Star)];
    private GridLength[] _twoRows = [new(1, GridUnitType.Star), new(5), new(290)];
    private GridLength[] _fourRows = [new(1, GridUnitType.Star), new(5), new(1, GridUnitType.Star), new(5), new(290)];

    public ViewportWorkspace()
    {
        InitializeComponent();
        _views = [(CameraView, CameraPanel), (TopView, TopPanel), (FrontView, FrontPanel), (SideView, SidePanel)];
        GridViews = [TopView, FrontView, SideView];
        _activeView = _activeGrid = TopView;
        foreach (var entry in _views)
        {
            void ActivateVisibleView()
            {
                if (_dialogs?.BlocksInput != true && entry.Panel.IsEffectivelyVisible && entry.Panel.IsEffectivelyEnabled)
                    Activate(entry.View);
            }
            entry.Panel.AddHandler(PointerPressedEvent, (_, _) => ActivateVisibleView(), RoutingStrategies.Tunnel);
            entry.Panel.AddHandler(GotFocusEvent, (_, _) => ActivateVisibleView(), RoutingStrategies.Bubble, handledEventsToo: true);
        }
        CameraView.RendererStatusChanged += (_, _) => Dispatcher.UIThread.Post(RefreshCameraControls);
        CameraView.WalkErrorChanged += error =>
        {
            _walkError = error;
            RefreshConsoleOutput();
            if (error is not null && !CameraView.WalkMode) ShowConsole();
        };
        CameraView.GlassShatterErrorChanged += error =>
        {
            _glassShatterError = error;
            RefreshConsoleOutput();
            if (error is not null) ShowConsole();
        };
        CameraView.NavigationModeChanged += RefreshCameraControls;
        CameraView.PhysicsPlacementChanged += RefreshCameraControls;
        CameraView.FoliageBrushChanged += CameraFoliageBrush.SetBrush;
        AssetBrowserTabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, AssetBrowserTabs)) BrowserTabChanged?.Invoke();
        };
        FilmLightTint.PreserveColorScale = FilmDarkTint.PreserveColorScale = true;
        foreach (var slider in new[] { FilmBrightness, FilmContrast, FilmDesaturation })
            slider.PropertyChanged += (_, change) =>
            {
                if (change.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty)
                    UpdateFilmPreview();
            };
        FilmLightTint.SelectedColorChanged += UpdateFilmPreview;
        FilmDarkTint.SelectedColorChanged += UpdateFilmPreview;
        UpdateFilmPreview();
        FogColor.PreserveColorScale = true;
        FogColor.SelectedColor = MapFogProperties.Default.Color;
        FogColor.SelectedColorChanged += () => UpdateFogDraft();
        foreach (var field in new[] { FogStart, FogHalfDistance, FogMaxOpacity })
        {
            field.LostFocus += (_, _) => FinishFogEdit();
            field.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter) FinishFogEdit();
            };
        }
        FogColor.AddHandler(PointerReleasedEvent, (_, _) => FinishFogEdit(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        FogColor.AddHandler(KeyUpEvent, (_, _) => FinishFogEdit(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        FogColor.AddHandler(LostFocusEvent, (_, _) => FinishFogEdit(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        UpdateFogDraft();
        RefreshCameraControls();
        ApplyLayout();
    }

    internal CameraViewport Camera => CameraView;
    internal MaterialBrowser Materials => MaterialBrowserView;
    internal XModelBrowser Models => XModelBrowserView;
    internal PrefabBrowser Prefabs => PrefabBrowserView;
    internal DestructibleBrowser Destructibles => DestructibleBrowserView;
    internal WeaponBrowser Weapons => WeaponBrowserView;
    internal FxSoundBrowser FxBrowser => FxBrowserView;
    internal FxSoundBrowser SoundBrowser => SoundBrowserView;
    internal bool MapFxEnabled => MapFxToggle.IsChecked == true;
    internal bool MapSoundsEnabled => MapSoundsToggle.IsChecked == true;
    internal IReadOnlyList<OrthoViewport> GridViews { get; }
    internal bool FourViews => _fourViews;
    internal bool IsMaximized => _maximized;
    internal bool MaterialsVisible => _materialsVisible;
    internal SelectionInspector Inspector => SelectionPanel;
    internal OrthoPlane ActivePlane => _activeGrid.Plane;
    internal event Action? LayoutChanged;
    internal event Action? BrowserTabChanged;
    internal event Action<bool>? MapFxPreviewChanged;
    internal event Action? MapFxPauseRequested;
    internal event Action? MapFxRestartRequested;
    internal event Action<bool>? MapSoundsPreviewChanged;

    internal void SetMapFxPlaybackState(bool active, bool paused, bool finished = false)
    {
        MapFxTransport.IsVisible = MapFxEnabled;
        MapFxPauseButton.IsEnabled = MapFxEnabled && active && !finished;
        MapFxRestartButton.IsEnabled = MapFxEnabled && active;
        ToolTip.SetTip(MapFxRestartButton, finished ? "Replay placed FX" : "Restart placed FX preview");
        Avalonia.Automation.AutomationProperties.SetName(MapFxRestartButton,
            finished ? "Replay placed FX" : "Restart placed FX preview");
        MapFxPauseIcon.IsVisible = !paused;
        MapFxResumeIcon.IsVisible = paused;
        ToolTip.SetTip(MapFxPauseButton, paused ? "Resume placed FX preview" : "Pause placed FX preview");
        Avalonia.Automation.AutomationProperties.SetName(MapFxPauseButton,
            paused ? "Resume placed FX preview" : "Pause placed FX preview");
    }

    internal void SetCompiledPreview(CompiledBspPreview? preview)
    {
        if (!_compiledPreviewVisible && preview is not null)
        {
            SaveLayout();
            _activeBeforeCompiledPreview = _activeView;
        }
        _compiledPreviewVisible = preview is not null;
        CameraView.CompiledPreview = preview;
        if (preview is not null)
        {
            CloseFogSettings();
            FilmPreviewPanel.IsVisible = false;
        }
        PreviewLights.IsEnabled = preview is null;
        PreviewMaterialMode.IsEnabled = preview is null;
        PreviewMaterialMode.SelectedIndex = (int)(preview is null ? CameraView.MaterialMode : CameraMaterialMode.Game);
        ToolTip.SetTip(PreviewLights, preview is null
            ? "Preview sunlight, point and spot lights with shadows"
            : "Compiled BSP uses its baked lighting and shadows");
        if (preview is null && _activeBeforeCompiledPreview is { } active)
        {
            _activeView = active;
            _activeBeforeCompiledPreview = null;
        }
        ApplyLayout();
        RefreshCameraControls();
        if (_compiledPreviewVisible) CameraView.Focus();
    }

    internal void InitializeActions(EditorDialogs dialogs, Action finishGestures)
    {
        _dialogs = dialogs;
        _finishGestures = finishGestures;
    }

    internal void InitializeFogActions(EditorSession session) => _fogSession = session;

    internal void RefreshFog(EditorSession session)
    {
        MapEntity world = session.Document.World;
        var keys = ReadFogKeys(world);
        if (ReferenceEquals(world, _fogSourceWorld) && keys == _fogSourceKeys) return;
        _editingFog = false;
        _fogSourceWorld = world;
        _fogSourceKeys = keys;
        MapFogProperties.TryRead(world, out _authoredFog, out _fogSourceError);
        LoadFogDraft(_authoredFog);
    }

    private static (string? Color, string? Start, string? Half, string? Opacity) ReadFogKeys(MapEntity world) =>
        (world.Properties.GetValueOrDefault("fog_color"),
         world.Properties.GetValueOrDefault("fog_start"),
         world.Properties.GetValueOrDefault("fog_half_distance"),
         world.Properties.GetValueOrDefault("fog_max_opacity"));

    internal void FinishFogEdit()
    {
        if (!_editingFog) return;
        _editingFog = false;
        _fogSession?.CompleteEdit(true);
    }

    internal void SetWorkspace(WorkspacePreset preset)
    {
        if (_preset == preset) return;
        SaveLayout();
        _preset = preset;
        _fourViews = _viewCounts[preset];
        _maximized = false;
        ApplyLayout();
    }

    internal void SetFourViews(bool enabled)
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        _viewCounts[_preset] = _fourViews = enabled;
        _maximized = false;
        ApplyLayout();
        FocusActiveView();
    }

    internal void ToggleMaximize()
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        _maximized = !_maximized;
        ApplyLayout();
        FocusActiveView();
    }

    internal void ToggleMaterials()
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        _materialsVisible = _maximized || !_materialsVisible;
        _maximized = false;
        ApplyLayout();
        FocusActiveView();
    }

    internal void ShowMaterials() => ShowBrowser(0);
    internal void ShowModels() => ShowBrowser(1);
    internal void ShowPrefabs() => ShowBrowser(2);
    internal void ShowFxSounds(bool isSound) => ShowBrowser(isSound ? 4 : 3);
    internal void ShowWeapons() => ShowBrowser(6);
    internal void DisableMapPreviews()
    {
        MapFxToggle.IsChecked = false;
        SetMapFxPlaybackState(false, false);
        MapSoundsToggle.IsChecked = false;
    }

    private void ShowBrowser(int index)
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        _materialsVisible = true;
        _maximized = false;
        AssetBrowserTabs.SelectedIndex = index;
        ApplyLayout();
    }

    internal void ShowGrid(OrthoPlane plane)
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        _activeGrid = GridViews.First(view => view.Plane == plane);
        Activate(_activeGrid);
        ApplyLayout();
        FocusActiveView();
    }

    internal void ShowCamera()
    {
        if (_dialogs?.BlocksInput == true) return;
        _finishGestures?.Invoke();
        SaveLayout();
        Activate(CameraView);
        ApplyLayout();
        FocusActiveView();
    }

    internal void ShowFogSettings()
    {
        if (_dialogs?.BlocksInput == true || _compiledPreviewVisible) return;
        ShowCamera();
        FilmPreviewPanel.IsVisible = false;
        FogPreviewPanel.IsVisible = true;
    }

    internal void ShowFilmSettings()
    {
        if (_dialogs?.BlocksInput == true || _compiledPreviewVisible) return;
        ShowCamera();
        CloseFogSettings();
        FilmPreviewPanel.IsVisible = true;
        FilmBrightness.Focus();
    }

    internal void CyclePlane() => ShowGrid((OrthoPlane)(((int)_activeGrid.Plane + 1) % GridViews.Count));

    internal void FocusActiveView()
    {
        if (_dialogs?.BlocksInput != true && _activeView.IsEffectivelyVisible && _activeView.IsEffectivelyEnabled)
            _activeView.Focus();
    }

    private void Activate(Control view)
    {
        if (!ReferenceEquals(view, CameraView)) { CameraView.StopPhysicsPlacement(); CameraView.StopWalk(); }
        _activeView = view;
        if (view is OrthoViewport grid) _activeGrid = grid;
        foreach (var entry in _views) entry.Panel.Classes.Set("activeViewport", ReferenceEquals(entry.View, view));
    }

    private void SaveLayout()
    {
        if (_maximized || _compiledPreviewVisible) return;
        GridLength[] columns = LayoutGrid.ColumnDefinitions.Take(3).Select(column => column.Width).ToArray();
        GridLength[] rows = LayoutGrid.RowDefinitions.Select(row => row.Height).ToArray();
        if (ClassicLayout)
        {
            _classicRows = rows;
            _classicColumns = columns;
            return;
        }
        GridLength[] previousRows = _fourViews ? _fourRows : SimpleLayout ? _simpleRows : _twoRows;
        if (!_materialsVisible)
        {
            rows[^1] = previousRows[^1];
            rows[^2] = previousRows[^2];
        }
        if (_fourViews) { _fourColumns = columns; _fourRows = rows; }
        else if (SimpleLayout) { _simpleColumns = columns; _simpleRows = rows; }
        else { _twoColumns = columns; _twoRows = rows; }
    }

    private void ApplyLayout()
    {
        // Keep every view attached: layout changes preserve navigation and renderer resources.
        if (SelectionPanel.IsVisible && LayoutGrid.ColumnDefinitions.Count == 5)
            _inspectorWidth = LayoutGrid.ColumnDefinitions[4].Width;
        foreach (var entry in _views)
        {
            entry.Panel.IsVisible = false;
            Place(entry.Panel, 0, 0);
        }
        ClassicRowSplitter.IsVisible = false;
        if (_compiledPreviewVisible)
        {
            ColumnSplitter.IsVisible = ViewRowSplitter.IsVisible = MaterialSplitter.IsVisible =
                AssetBrowserTabs.IsVisible = SelectionPanel.IsVisible = InspectorSplitter.IsVisible = false;
            LayoutGrid.ColumnDefinitions.Clear();
            LayoutGrid.RowDefinitions.Clear();
            LayoutGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            LayoutGrid.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            Place(CameraPanel, 0, 0);
            CameraPanel.IsVisible = true;
            Activate(CameraView);
            LayoutChanged?.Invoke();
            return;
        }
        ColumnSplitter.IsVisible = !_maximized;
        ViewRowSplitter.IsVisible = !_maximized && _fourViews;
        MaterialSplitter.IsVisible = AssetBrowserTabs.IsVisible = !_maximized && _materialsVisible;
        LayoutGrid.ColumnDefinitions.Clear();
        LayoutGrid.RowDefinitions.Clear();
        GridLength[] widths = ClassicLayout ? _classicColumns : _fourViews ? _fourColumns : SimpleLayout ? _simpleColumns : _twoColumns;
        foreach (GridLength width in _maximized ? [new GridLength(1, GridUnitType.Star)] : widths)
            LayoutGrid.ColumnDefinitions.Add(new ColumnDefinition(width) { MinWidth = width.IsStar ? 160 : 0 });
        GridLength[] heights = _maximized ? [new(1, GridUnitType.Star)] :
            (ClassicLayout ? _classicRows : _fourViews ? _fourRows : SimpleLayout ? _simpleRows : _twoRows).ToArray();
        if (!_maximized && !ClassicLayout && !_materialsVisible) heights[^1] = heights[^2] = new GridLength(0);
        for (int i = 0; i < heights.Length; i++)
            LayoutGrid.RowDefinitions.Add(new RowDefinition(heights[i])
            {
                MinHeight = heights[i].IsStar ? 120 : !_maximized && _materialsVisible && i == heights.Length - 1 ? 220 : 0
            });
        if (!_maximized)
        {
            LayoutGrid.ColumnDefinitions.Add(new ColumnDefinition());
            LayoutGrid.ColumnDefinitions.Add(new ColumnDefinition());
            int inspectorRows = SimpleLayout ? heights.Length - 2 : heights.Length;
            Place(InspectorSplitter, 3, 0, rowSpan: inspectorRows);
            Place(SelectionPanel, 4, 0, rowSpan: inspectorRows);
        }
        ApplyInspectorVisibility();
        if (_maximized)
            _views.First(entry => ReferenceEquals(entry.View, _activeView)).Panel.IsVisible = true;
        else if (ClassicLayout)
        {
            Place(TopPanel, 0, 0);
            Place(FrontPanel, 0, 2);
            Place(SidePanel, 0, 4);
            Place(CameraPanel, 2, 0, rowSpan: _materialsVisible ? 3 : 5);
            Place(AssetBrowserTabs, 2, 4);
            Place(ColumnSplitter, 1, 0, rowSpan: 5);
            Place(ViewRowSplitter, 0, 1);
            Place(ClassicRowSplitter, 0, 3, columnSpan: _materialsVisible ? 3 : 1);
            ClassicRowSplitter.IsVisible = true;
            MaterialSplitter.IsVisible = false;
            foreach (var entry in _views) entry.Panel.IsVisible = true;
        }
        else if (_fourViews)
        {
            Place(TopPanel, 0, 0); Place(CameraPanel, 2, 0);
            Place(FrontPanel, 0, 2); Place(SidePanel, 2, 2);
            foreach (var entry in _views) entry.Panel.IsVisible = true;
            Place(ColumnSplitter, 1, 0, rowSpan: 3);
            Place(ViewRowSplitter, 0, 1, columnSpan: 3);
            Place(MaterialSplitter, 0, 3, columnSpan: SimpleLayout ? 5 : 3);
            Place(AssetBrowserTabs, 0, 4, columnSpan: SimpleLayout ? 5 : 3);
        }
        else
        {
            var gridPanel = _views.First(entry => ReferenceEquals(entry.View, _activeGrid)).Panel;
            Place(gridPanel, 0, 0, rowSpan: SimpleLayout ? 1 : 3); gridPanel.IsVisible = true;
            Place(CameraPanel, 2, 0); CameraPanel.IsVisible = true;
            Place(ColumnSplitter, 1, 0, rowSpan: SimpleLayout ? 1 : 3);
            Place(MaterialSplitter, SimpleLayout ? 0 : 2, 1, columnSpan: SimpleLayout ? 5 : 1);
            Place(AssetBrowserTabs, SimpleLayout ? 0 : 2, 2, columnSpan: SimpleLayout ? 5 : 1);
        }
        foreach (var entry in _views)
            if (!entry.Panel.IsVisible && entry.View is OrthoViewport grid) grid.CancelGesture();
        Activate(_activeView);
        LayoutChanged?.Invoke();
    }

    internal void SetInspectorVisible(bool visible)
    {
        if (_inspectorVisible == visible) return;
        if (SelectionPanel.IsVisible && LayoutGrid.ColumnDefinitions.Count == 5)
            _inspectorWidth = LayoutGrid.ColumnDefinitions[4].Width;
        _inspectorVisible = visible;
        ApplyInspectorVisibility();
    }

    private void ApplyInspectorVisibility()
    {
        bool visible = _inspectorVisible && !_maximized && !_compiledPreviewVisible;
        InspectorSplitter.IsVisible = SelectionPanel.IsVisible = visible;
        if (LayoutGrid.ColumnDefinitions.Count != 5) return;
        LayoutGrid.ColumnDefinitions[3].Width = new GridLength(visible ? 5 : 0);
        LayoutGrid.ColumnDefinitions[4].MinWidth = visible ? 260 : 0;
        LayoutGrid.ColumnDefinitions[4].Width = visible ? _inspectorWidth : new GridLength(0);
    }

    private static void Place(Control control, int column, int row, int columnSpan = 1, int rowSpan = 1)
    {
        Grid.SetColumn(control, column); Grid.SetRow(control, row);
        Grid.SetColumnSpan(control, columnSpan); Grid.SetRowSpan(control, rowSpan);
    }

    private void PreviewLights_Changed(object? sender, RoutedEventArgs e)
    {
        if (CameraView is not null) CameraView.PreviewLighting = PreviewLights.IsChecked == true;
    }

    private void CameraPreview_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true)
        {
            CameraPreviewButton.IsChecked = false;
            return;
        }
        if (CameraPreviewButton.IsChecked == true) FlyoutBase.ShowAttachedFlyout(CameraPreviewButton);
        else FlyoutBase.GetAttachedFlyout(CameraPreviewButton)?.Hide();
    }

    private void CameraPreview_Closed(object? sender, EventArgs e) => CameraPreviewButton.IsChecked = false;

    private void PreviewFog_Changed(object? sender, RoutedEventArgs e) => UpdateFogDraft(applyToMap: false);

    private void PreviewMaterialMode_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_compiledPreviewVisible && CameraView is not null && sender is ComboBox { SelectedIndex: >= 0 } mode)
            CameraView.MaterialMode = (CameraMaterialMode)mode.SelectedIndex;
    }

    private void PreviewWater_Changed(object? sender, RoutedEventArgs e)
    {
        if (CameraView is not null) CameraView.PreviewWater = PreviewWater.IsChecked == true;
    }

    private void PreviewMaterialShaders_Changed(object? sender, RoutedEventArgs e)
    {
        if (CameraView is not null) CameraView.PreviewMaterialShaders = PreviewMaterialShaders.IsChecked == true;
    }

    internal void SetRecoveredPreview(bool recovered)
    {
        if (!recovered)
        {
            if (_materialModeBeforeRecovery is { } previous && CameraView.MaterialMode == CameraMaterialMode.Game)
                PreviewMaterialMode.SelectedIndex = (int)previous;
            _materialModeBeforeRecovery = null;
            return;
        }

        // Full-map trigger and player clip volumes can enclose the entire arena.
        _materialModeBeforeRecovery ??= CameraView.MaterialMode;
        PreviewMaterialMode.SelectedIndex = (int)CameraMaterialMode.Game;
        EnablePreviewLights();
        PreviewMaterialShaders.IsChecked = true;
    }

    internal void EnablePreviewLights()
    {
        if (CameraView.CompiledPreview is not null) return;
        PreviewLights.IsChecked = true;
        CameraView.PreviewLighting = true;
    }

    private void CloseFogSettings()
    {
        FinishFogEdit();
        FogPreviewPanel.IsVisible = false;
    }

    private void FogEnabled_Changed(object? sender, RoutedEventArgs e)
    {
        if (FogControls is not null)
            FogControls.IsEnabled = FogEnabled.IsChecked == true;
        UpdateFogDraft();
        if (!_updatingFog) FinishFogEdit();
    }

    private void FogDraft_Changed(object? sender, TextChangedEventArgs e) => UpdateFogDraft();

    private void LoadFogDraft(MapFogProperties? properties)
    {
        MapFogProperties values = properties ?? MapFogProperties.Default;
        _updatingFog = true;
        try
        {
            FogEnabled.IsChecked = properties is not null;
            FogStart.Text = values.StartDistance.ToString("R", CultureInfo.InvariantCulture);
            FogHalfDistance.Text = values.HalfDistance.ToString("R", CultureInfo.InvariantCulture);
            FogMaxOpacity.Text = values.MaxOpacity.ToString("R", CultureInfo.InvariantCulture);
            FogColor.SelectedColor = values.Color;
        }
        finally { _updatingFog = false; }
        FogControls.IsEnabled = properties is not null;
        UpdateFogDraft();
    }

    private bool TryGetFogDraft(out MapFogProperties? properties, out string? error)
    {
        properties = null;
        error = null;
        if (FogEnabled.IsChecked != true) return true;
        if (!float.TryParse(FogStart.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float start) ||
            !float.TryParse(FogHalfDistance.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float half) ||
            !float.TryParse(FogMaxOpacity.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float opacity))
        {
            error = "Enter numeric fog start, half distance, and maximum opacity values.";
            return false;
        }
        var values = new MapFogProperties
        {
            Color = FogColor.SelectedColor, StartDistance = start,
            HalfDistance = half, MaxOpacity = opacity
        };
        error = values.Validate();
        if (error is not null) return false;
        properties = values;
        return true;
    }

    private void UpdateFogDraft(bool applyToMap = true)
    {
        if (_updatingFog || CameraView is null || FogError is null) return;
        bool valid = TryGetFogDraft(out MapFogProperties? draft, out string? draftError);
        string? error = _fogSourceError ?? draftError;
        if (applyToMap && valid && error is null && _fogSession is not null && _dialogs?.BlocksInput != true)
            TryApplyFogDraft(out error);
        FogError.Text = error;
        FogError.IsVisible = error is not null;
        CameraView.FogAdjustment = valid && error is null && PreviewFog.IsChecked == true && draft is { } values
            ? new FogPreview(true, values.Color, values.StartDistance, values.HalfDistance, values.MaxOpacity)
            : FogPreview.Disabled;
    }

    internal bool TryApplyFogDraft(out string? error)
    {
        error = null;
        if (_fogSession is null || _fogSourceWorld is null ||
            !ReferenceEquals(_fogSourceWorld, _fogSession.Document.World) ||
            _fogSourceKeys != ReadFogKeys(_fogSourceWorld))
        {
            error = "Fog controls are out of sync with the current map. Refresh the editor before building.";
            return false;
        }
        if (_fogSourceError is not null)
        {
            error = _fogSourceError;
            return false;
        }
        if (!TryGetFogDraft(out MapFogProperties? draft, out error)) return false;
        if (draft == _authoredFog) return true;
        if (!_editingFog)
        {
            _finishGestures?.Invoke();
            _fogSession.BeginEdit();
            _editingFog = true;
        }
        MapEntity world = _fogSession.Document.World;
        if (draft is { } values) values.ApplyTo(world);
        else MapFogProperties.RemoveFrom(world);
        // Keep the controls and caret intact when the completed edit refreshes the editor.
        _fogSourceKeys = ReadFogKeys(world);
        _authoredFog = draft;
        return true;
    }

    private void PreviewFilm_Changed(object? sender, RoutedEventArgs e) => UpdateFilmPreview();

    private void FilmReset_Click(object? sender, RoutedEventArgs e)
    {
        _updatingFilm = true;
        try
        {
            FilmBrightness.Value = 0;
            FilmContrast.Value = 1;
            FilmDesaturation.Value = 0;
            FilmLightTint.SelectedColor = FilmDarkTint.SelectedColor = Vector3.One;
        }
        finally { _updatingFilm = false; }
        UpdateFilmPreview();
    }

    private void UpdateFilmPreview()
    {
        if (_updatingFilm || CameraView is null) return;
        FilmBrightnessValue.Text = $"{FilmBrightness.Value:+0.00;-0.00;0.00}";
        FilmContrastValue.Text = $"{FilmContrast.Value:0.00}×";
        FilmDesaturationValue.Text = $"{FilmDesaturation.Value:P0}";
        CameraView.FilmAdjustment = PreviewFilm.IsChecked == true
            ? new FilmPreview((float)FilmBrightness.Value, (float)FilmContrast.Value,
                (float)FilmDesaturation.Value, DisplayTint(FilmLightTint.SelectedColor), DisplayTint(FilmDarkTint.SelectedColor))
            : FilmPreview.Neutral;
    }

    private static Vector3 DisplayTint(Vector3 linear) => new(
        MathF.Sqrt(Math.Clamp(linear.X, 0, 1)),
        MathF.Sqrt(Math.Clamp(linear.Y, 0, 1)),
        MathF.Sqrt(Math.Clamp(linear.Z, 0, 1)));

    private void CloseFilm_Click(object? sender, RoutedEventArgs e) => FilmPreviewPanel.IsVisible = false;
    private void CloseFog_Click(object? sender, RoutedEventArgs e) => CloseFogSettings();

    private void Labels_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (GridViews is null || sender is not ComboBox { SelectedIndex: >= 0 } combo) return;
        OrthoViewport view = (combo.Tag as string) switch
        {
            "Front" => FrontView,
            "Side" => SideView,
            _ => TopView
        };
        view.LabelMode = (EntityLabelMode)combo.SelectedIndex;
    }

    private void EditorCamera_Changed(object? sender, RoutedEventArgs e)
    {
        if (_updatingCameraControls || CameraView is null || _dialogs?.BlocksInput == true) return;
        CameraView.StopWalk();
        CameraView.FlyMode = false;
        RefreshCameraControls();
        CameraView.Focus();
    }

    private void FlyCamera_Changed(object? sender, RoutedEventArgs e)
    {
        if (_updatingCameraControls || CameraView is null || _dialogs?.BlocksInput == true) return;
        CameraView.FlyMode = FlyCamera.IsChecked == true;
        CameraView.Focus();
    }

    private void WalkCamera_Changed(object? sender, RoutedEventArgs e)
    {
        if (_updatingCameraControls || CameraView is null || _dialogs?.BlocksInput == true) return;
        if (WalkCamera.IsChecked == true) CameraView.StartWalk();
        else CameraView.StopWalk();
        RefreshCameraControls();
        CameraView.Focus();
    }

    private void ResetWalkCamera_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput != true) CameraView.ResetWalk();
    }

    private void PhysicsDrop_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true) return;
        if (CameraView.PhysicsPlacementRunning) CameraView.PausePhysicsPlacement();
        else CameraView.ResumePhysicsPlacement();
    }

    private void PhysicsReset_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput != true) CameraView.ResetPhysicsPlacement();
    }

    private void PhysicsApply_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput != true) CameraView.ApplyPhysicsPlacement();
    }

    private void PhysicsCancel_Click(object? sender, RoutedEventArgs e) => CameraView.StopPhysicsPlacement();

    private void ShowWalkPlayer_Changed(object? sender, RoutedEventArgs e)
    {
        if (_updatingCameraControls || CameraView is null || _dialogs?.BlocksInput == true) return;
        CameraView.ShowWalkPlayer = ShowWalkPlayer.IsChecked == true;
        CameraView.Focus();
    }

    private void MapFx_Changed(object? sender, RoutedEventArgs e)
    {
        if (CameraView is null || _dialogs?.BlocksInput == true) return;
        SetMapFxPlaybackState(false, false);
        MapFxPreviewChanged?.Invoke(MapFxEnabled);
    }

    private void MapFxPause_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || !MapFxEnabled || !MapFxPauseButton.IsEnabled) return;
        MapFxPauseRequested?.Invoke();
    }

    private void MapFxRestart_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || !MapFxEnabled || !MapFxRestartButton.IsEnabled) return;
        MapFxRestartRequested?.Invoke();
    }

    private void MapSounds_Changed(object? sender, RoutedEventArgs e)
    {
        if (CameraView is null || _dialogs?.BlocksInput == true) return;
        MapSoundsPreviewChanged?.Invoke(MapSoundsEnabled);
    }

    private void RefreshCameraControls()
    {
        _updatingCameraControls = true;
        try
        {
            EditorCamera.IsChecked = !CameraView.FlyMode && !CameraView.WalkMode;
            FlyCamera.IsChecked = CameraView.FlyMode;
            WalkCamera.IsChecked = CameraView.WalkMode;
            WalkCamera.IsEnabled = !_compiledPreviewVisible;
            PhysicsPlacementControls.IsVisible = CameraView.PhysicsPlacementActive;
            PhysicsDrop.Content = CameraView.PhysicsPlacementRunning ? "Pause" :
                CameraView.PhysicsPlacementHasStarted ? "Resume" : "Drop";
            PhysicsDrop.IsEnabled = CameraView.PhysicsPlacementActive && !CameraView.PhysicsPlacementNeedsReset &&
                !CameraView.PhysicsPlacementSettled && !CameraView.PhysicsPlacementPreparing;
            PhysicsReset.IsEnabled = !CameraView.PhysicsPlacementPreparing &&
                (CameraView.PhysicsPlacementHasStarted || CameraView.PhysicsPlacementNeedsReset);
            PhysicsApply.IsEnabled = CameraView.PhysicsPlacementActive && CameraView.PhysicsPlacementHasChanges &&
                !CameraView.PhysicsPlacementNeedsReset;
            string placementState = CameraView.PhysicsPlacementNeedsReset ? "Reset to try again, or Cancel" :
                CameraView.PhysicsPlacementSettled ? "Settled — choose Keep placement, or Reset to try again" :
                CameraView.PhysicsPlacementRunning ? "Dropping — pause whenever you like" :
                CameraView.PhysicsPlacementHasStarted ? "Paused — resume or choose Keep placement" : "Ready to drop";
            int objectCount = CameraView.PhysicsPlacementObjectCount;
            PhysicsPlacementStatus.Text = CameraView.PhysicsPlacementPreparing ? "Preparing collision… You can cancel at any time." :
                $"{objectCount} {(objectCount == 1 ? "object" : "objects")} - {placementState}";
            ResetWalkCamera.IsVisible = CameraView.WalkMode;
            WalkPlayerControls.IsVisible = CameraView.WalkMode;
            ShowWalkPlayer.IsChecked = CameraView.ShowWalkPlayer;
            WalkPlayerStatus.Text = CameraView.WalkPlayerStatus;
            WalkPauseStatus.Text = CameraView.WalkMode && CameraView.WalkNeedsReset ? "Walk paused - Reset to recover or Esc to exit" :
                CameraView.WalkMode && CameraView.WalkPaused ? "Walk paused - Click camera to resume - Reset to recover" : null;
            WalkPauseNotice.IsVisible = WalkPauseStatus.Text is not null;
        }
        finally { _updatingCameraControls = false; }
        RefreshConsoleOutput();
        ToolTip.SetTip(WalkCamera, CameraViewport.WalkProfile +
            "\nSolid world/group brushes, player clips and terrain/patches, including hidden geometry. Models need player clips. " +
            "No swimming, crouch/prone, mantle, ladders or moving entities.\nWASD move - Hold Shift run - Space jump - Right-drag look - R reset - Esc exit.");
        CameraControlsHint.Text = _compiledPreviewVisible
            ? "Read-only BSP - Right-drag orbit - Middle-drag pan - Scroll zoom - Fly for WASD"
            : CameraView.PhysicsPlacementActive
            ? "Physics placement - Right-drag orbit - Middle-drag pan - Scroll zoom\nRight-click for physics controls - Escape cancels the preview"
            : CameraView.WalkMode
            ? (WalkPauseStatus.Text ?? "Walk - WASD move - Hold Shift run - Space jump - Right-drag look") +
              "\nR reset - Esc restore camera - Approximate standing traversal" +
              "\nHidden geometry collides - Models need player clips - No swimming"
            : CameraView.FlyMode
            ? "Fly - WASD move - Q/E down/up - Right-drag look\nShift faster - Scroll move - End frame - Esc orbit"
            : "Right-drag orbit - Shift+right-drag or middle-drag pan\nHold right + WASD move - Scroll zoom - End frame - Right-click objects";
    }

    private void Maximize_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || sender is not Button { Tag: string tag } || !int.TryParse(tag, out int index)) return;
        Activate(_views[index].View);
        ToggleMaximize();
    }

    private void CyclePlane_Click(object? sender, RoutedEventArgs e) => CyclePlane();
}
