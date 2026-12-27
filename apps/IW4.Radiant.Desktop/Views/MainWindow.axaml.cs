using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Viewports.Orthographic;
using IW4.Studio.Desktop.Themes;

namespace IW4.Radiant.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly EditorSession _session = new();
    private readonly RadiantSettings _settings = RadiantSettings.Load();
    private readonly ThemeService _themes;
    private readonly EditorDialogs _dialogs;
    private readonly MapFileCommands _files;
    private bool _ready;
    private bool _updatingControls;
    private bool _inspectorVisible = true;
    private readonly Dictionary<WorkspacePreset, bool> _inspectorByWorkspace = [];
    private SelectionInspector Inspector => Workspace.Inspector;
    private EditorTool _shownTool;
    private bool _activatingFoliage;

    public MainWindow()
    {
        var application = Application.Current ?? throw new InvalidOperationException("Radiant requires an initialized application.");
        _themes = new ThemeService(application, _settings.SelectedTheme);
        _soundAudition = new(_previewAudio);
        _mapSoundPreview = new(_previewAudio);
        _destructibleAudio = new(_previewAudio);
        InitializeComponent();
        _dialogs = new EditorDialogs(this, SetStatus);
        _files = new MapFileCommands(this, _session, _dialogs, FinishGestures, FrameLoadedMap, SetStatus,
            ClearLeakPath, LoadRecoveredAssetsAsync);
        Inspector.InitializeActions(_session, _dialogs, FinishGestures, Workspace.Materials,
            ResolveMaterial, () => Workspace.ActivePlane, name => ResolveMaterial(name)?.Surface.SupportsAlpha == true,
            name => ResolveMaterial(name)?.UsesVertexColor == true, SetStatus,
            () => Workspace.Camera.CompiledPreview is null, Workspace.EnablePreviewLights);
        Inspector.WaterAppearanceRequested += ApplyWaterVolume;
        Inspector.MaterialBrowserRequested += () =>
        {
            if (_session.Tool == EditorTool.Brush) SetTool(EditorTool.Select);
            ShowMaterialPicker();
        };
        Inspector.BrushKindRequested += ApplyBrushKind;
        Inspector.BrushToolMaterialRequested += ApplyContextToolMaterial;
        Inspector.CompleteWaterVolumeRequested += CompleteWaterVolume;
        Inspector.FogSettingsRequested += Workspace.ShowFogSettings;
        Inspector.FilmSettingsRequested += Workspace.ShowFilmSettings;
        Workspace.InitializeActions(_dialogs, FinishGestures);
        Workspace.InitializeFogActions(_session);
        Workspace.LayoutChanged += RefreshLayoutControls;
        Workspace.Materials.InitializeActions(this, _session, _dialogs, FinishGestures, SetStatus, FindBootstrapAssets);
        InitializeAuthoring();
        InitializePainterTools();
        var gridViews = Workspace.GridViews;
        foreach (var view in gridViews)
        {
            view.Session = _session;
            view.CanAcceptModelDrop = () => !_dialogs.BlocksInput;
            view.CursorStatusChanged += SetStatus;
            view.BrushKindRequested += ApplyBrushKind;
            view.ToolMaterialNames = () => Workspace.Materials.ToolMaterialNames;
            view.BrushToolMaterialRequested += ApplyContextToolMaterial;
            view.WaterRequested += ApplyWaterVolume;
            view.ScriptRequested += ShowEntityScript;
            view.EntityInspectorRequested += entity =>
            {
                if (!ReferenceEquals(_session.Selection.Active, entity)) _session.Select(entity);
                if (entity.ClassName == "func_group") Inspector.ShowOrganization();
                else if (entity.ClassName == "misc_prefab") Workspace.ShowPrefabs();
                else if (entity.ClassName == "light") ShowInspectorSection(Inspector.ShowEntity);
                else Inspector.ShowEntity();
            };
            view.ModelsRequested += Workspace.ShowModels;
            view.PrefabsRequested += Workspace.ShowPrefabs;
            view.OrganizationRequested += Inspector.ShowOrganization;
            view.ClipPreviewChanged += RefreshClipControls;
            view.ClipStarted += () =>
            {
                if (_session.Tool != EditorTool.Clip) return;
                foreach (var other in gridViews)
                    if (!ReferenceEquals(other, view)) other.CancelGesture();
            };
        }
        Workspace.Camera.Session = _session;
        Workspace.Camera.CanAcceptAssetDrop = () => !_dialogs.BlocksInput;
        Workspace.Camera.CanWalk = () => !_dialogs.BlocksInput;
        Workspace.Camera.ResolvePlayerAssets = FindBootstrapAssets;
        Workspace.Camera.InteractionStatusChanged += SetStatus;
        Workspace.Camera.RendererStatusChanged += OnCompiledPreviewRendererStatus;
        Workspace.Camera.BrushKindRequested += ApplyBrushKind;
        Workspace.Camera.ToolMaterialNames = () => Workspace.Materials.ToolMaterialNames;
        Workspace.Camera.BrushToolMaterialRequested += ApplyContextToolMaterial;
        Workspace.Camera.WaterRequested += ApplyWaterVolume;
        Workspace.Camera.ScriptRequested += ShowEntityScript;
        Workspace.Camera.EntityInspectorRequested += entity =>
        {
            if (!ReferenceEquals(_session.Selection.Active, entity)) _session.Select(entity);
            ShowInspectorSection(Inspector.ShowEntity);
        };
        Workspace.Camera.CreateModelPlayerClipRequested += async () => await CreateModelPlayerClipAsync();
        Workspace.Camera.ResolveMaterial = ResolveMaterial;
        _session.Changed += (_, _) =>
        {
            _waterDefinitionsDirty = true;
            RefreshEditor();
            UpdateCompiledPreviewState();
        };
        GridCombo.ItemsSource = GridSizes;
        GridCombo.SelectedItem = "16";
        TransformCombo.ItemsSource = new[] { "Move", "Rotate", "Scale" };
        TransformCombo.SelectedIndex = 0;
        ClipCombo.ItemsSource = new[] { "Split both", "Keep left", "Keep right" };
        ClipCombo.SelectedIndex = 0;
        _ready = true;
        ApplyWorkspace(_settings.Workspace);
        RefreshEditor();
        if (OperatingSystem.IsMacOS())
        {
            RedoMenu.InputGesture = new KeyGesture(Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
            ToolTip.SetTip(RedoToolbar, "Redo (⌘⇧Z)");
        }
        RefreshThemeMenu();
        InitializePlatformMenu();
        SetStatus("Click an object to select it. Choose Brush (Q) to draw in a grid.");
        Closed += (_, _) => { _userGuideWindow?.Close(); _mapScriptsWindow?.Close(); Workspace.Camera.StopPhysicsPlacement(); Workspace.Camera.StopGlassShatter(); Inspector.ReleaseImages(); Workspace.Materials.ReleaseImages(); Workspace.Models.ReleaseImages(); _previewAudio.Dispose(); };
        Deactivated += (_, _) => { Workspace.FinishFogEdit(); Workspace.Camera.PausePhysicsPlacement(); Workspace.Camera.FinishGesture(cancel: true); };
        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
    }

    private void RefreshEditor()
    {
        if (!_ready) return;
        RefreshDestructiblePreview();
        if (_shownTool != _session.Tool)
        {
            _shownTool = _session.Tool;
            if (_shownTool is EditorTool.Terrain or EditorTool.Sculpt) Workspace.ShowGrid(OrthoPlane.Top);
        }
        RefreshWindowTitle();
        Inspector.Painter.UpdateMapContext(_session.FilePath, _session.Prefabs);
        Workspace.RefreshFog(_session);
        Workspace.Camera.RefreshScene();
        UndoMenu.IsEnabled = UndoToolbar.IsEnabled = _session.CanUndo;
        RedoMenu.IsEnabled = RedoToolbar.IsEnabled = _session.CanRedo;
        DuplicateToolbar.IsEnabled = DuplicateMenu.IsEnabled = DeleteToolbar.IsEnabled = DeleteMenu.IsEnabled =
            _session.Selection.Count > 0 && _session.Selection.Items.All(item => item is MapBrush or MapEntity or MapTerrain) &&
            _session.Selection.Items.Any(SelectionGeometry.CanTransform);
        ApplyPlayerClipMenu.IsEnabled = PlayerClipEditing.CanApply(_session);
        CreateModelPlayerClipMenu.IsEnabled = PlayerClipEditing.CanGenerateFromModels(_session);
        ShowScriptMenu.IsEnabled = SelectedScriptEntity() is not null;
        (ToggleButton Button, EditorTool Tool)[] tools =
            [(TerrainTool, EditorTool.Terrain), (SculptTool, EditorTool.Sculpt),
             (FaceTool, EditorTool.Face), (VertexTool, EditorTool.Vertex), (ClipTool, EditorTool.Clip)];
        foreach (var tool in tools)
            tool.Button.IsChecked = tool.Tool == _session.Tool;
        RefreshToolOptions();
        RefreshClipControls();
        RefreshPhaseBControls();
        Inspector.RefreshSelection(_session);
        UpdateDestructiblePreviewPanel();
        Workspace.SoundBrowser.RefreshSelectedSound(SelectedSoundMarker() is not null);
        Workspace.Prefabs.RefreshSelection(_session);
        RefreshEmitterPreview();
        SuggestEmitterSource();
        RefreshMapPreviews();
        _updatingControls = true;
        TransformCombo.SelectedIndex = (int)_session.TransformMode;
        ClipCombo.SelectedIndex = (int)_session.ClipMode;
        _updatingControls = false;
        int brushes = 0, terrains = 0, curves = 0, preserved = 0;
        foreach (MapEntity entity in _session.Document.Entities)
        {
            brushes += entity.Brushes.Count;
            terrains += entity.Terrains.Count;
            curves += entity.Terrains.Count(terrain => terrain.IsCurve);
            preserved += entity.PreservedPrimitives.Count;
        }
        int entities = _session.Document.Entities.Count;
        CountText.Text = $"{brushes} {(brushes == 1 ? "brush" : "brushes")} - {terrains - curves} terrain - " +
            $"{curves} {(curves == 1 ? "curve" : "curves")} - {entities} {(entities == 1 ? "entity" : "entities")} - " +
            $"{_session.Selection.Count} selected" +
            (preserved > 0 ? $" - {preserved} preserved {(preserved == 1 ? "primitive" : "primitives")}" : "");
    }

    private void RefreshWindowTitle()
    {
        string fileName = Path.GetFileName(_session.FilePath ?? "Untitled.map");
        string caption = (_session.IsDirty ? "*" : "") + fileName;
        if (_previewBspPath is not null) caption += " — compiled BSP preview";
        DocumentCaption.Text = caption;
        Title = $"{caption} — IW4 Radiant";
    }

    private void RefreshToolOptions()
    {
        bool painting = Inspector.Painter.IsPainting || Workspace.Camera.MistPaintingEnabled;
        bool placing = _session.HasPlacement;
        bool volume = _session.SelectionVolumeMode != SelectionVolumeMode.None;
        bool editing = !painting && !placing && !volume;
        SimpleSelectTool.IsChecked = SelectTool.IsChecked = editing && _session.Tool == EditorTool.Select;
        SimpleBrushTool.IsChecked = BrushTool.IsChecked = editing && _session.Tool == EditorTool.Brush;
        PainterOptions.IsVisible = painting;
        PainterOptions.Text = Workspace.Camera.MistPaintingEnabled
            ? Inspector.MistPainter.IsErasing
                ? "Mist - Drag to erase painted patches - Esc cancels a stroke"
                : "Mist - Click for one patch, drag for spaced patches - Esc cancels a stroke"
            : "Painter - Drag over camera surfaces to paint - Esc cancels a stroke";
        bool drawing = editing && _session.Tool is EditorTool.Terrain or EditorTool.Brush;
        bool needsMaterial = drawing && string.IsNullOrWhiteSpace(_session.Material);
        ToolPicker.Content = painting ? Workspace.Camera.MistPaintingEnabled ? "Paint mist" : "Paint models" :
            placing ? "Place " + _session.PlacementLabel : volume ? "Select volume" :
            _session.Tool is EditorTool.Select or EditorTool.Brush ? "More tools" : _session.Tool.ToString();
        CreationOptions.IsVisible = drawing || volume;
        BaseValue.IsEnabled = DepthValue.IsEnabled = drawing || volume;
        ChooseMaterialButton.IsVisible = needsMaterial;
        CreationHint.Text = _session.SelectionVolumeMode switch
        {
            SelectionVolumeMode.CompleteTall => "Drag to select objects fully inside the projected rectangle - Esc cancels",
            SelectionVolumeMode.PartialTall => "Drag to select objects touching the projected rectangle - Esc cancels",
            SelectionVolumeMode.Touching => "Base and Depth define the finite volume - drag to select touching objects",
            SelectionVolumeMode.Inside => "Base and Depth define the finite volume - drag to select contained objects",
            _ when needsMaterial => _session.Tool == EditorTool.Terrain
                ? "Choose a material, then drag in the Top grid." : "Choose a material, then drag in a grid.",
            _ when _session.Tool == EditorTool.Terrain => "Drag in the Top grid to draw terrain. Release to create.",
            _ => "Drag in a grid to draw each brush. Esc returns to Select."
        };
        ClipOptions.IsVisible = _session.Tool == EditorTool.Clip;
        ToolOptions.IsVisible = PainterOptions.IsVisible || CreationOptions.IsVisible || ClipOptions.IsVisible;
    }

    private void SetStatus(string message) => StatusText.Text = message;
    private void FinishGestures()
    {
        Workspace.FinishFogEdit();
        Workspace.Camera.StopPhysicsPlacement();
        Workspace.Camera.StopGlassShatter();
        Workspace.Camera.StopWalk();
        foreach (var view in Workspace.GridViews) view.CompleteGesture();
        Workspace.Camera.FinishGesture();
        if (_session.SelectionVolumeMode != SelectionVolumeMode.None)
        {
            _session.SelectionVolumeMode = SelectionVolumeMode.None;
            _session.Refresh();
        }
    }
    private void SetTool(EditorTool tool, OrthoPlane? gridPlane = null)
    {
        if (!_activatingFoliage) StopPainters();
        FinishGestures();
        if (_session.HasPlacement) _session.CancelPlacement();
        if (tool != EditorTool.Select) _session.SelectionVolumeMode = SelectionVolumeMode.None;
        if (_session.Tool != tool)
            _session.Selection.SetRange(_session.Selection.Items.Select(EditorSelection.Owner).Distinct().ToArray());
        _session.Tool = tool;
        if (tool is EditorTool.Terrain or EditorTool.Sculpt) Workspace.ShowGrid(OrthoPlane.Top);
        else if (tool is EditorTool.Brush or EditorTool.Clip) Workspace.ShowGrid(gridPlane ?? Workspace.ActivePlane);
        else if (tool == EditorTool.Face) Workspace.ShowCamera();
        _session.Refresh();
        Inspector.ShowTool(tool);
        SetStatus(tool switch
        {
            EditorTool.Terrain => "Drag a rectangle in XY to create terrain. Vertices per side controls the grid.",
            EditorTool.Sculpt => "Select terrain, choose Raise/lower, Smooth or Flatten in the inspector, then drag in XY. Escape cancels.",
            EditorTool.Face => "Click a face to select it; Shift-click toggles more faces. Apply materials in the browser and adjust UVs in Surfaces.",
            EditorTool.Vertex => "Drag projected corner or edge handles to reshape brushes; Shift-click toggles handle vertices.",
            EditorTool.Clip => "Select brushes, drag a clip line in a grid view, then choose Apply clip or press Enter. Left/right follows the line direction; Escape cancels.",
            EditorTool.Brush => "Drag in a grid to draw each brush. Esc returns to Select.",
            _ => "Click to select an object. Shift-click to toggle it. Drag in empty grid space to select an area."
        });
    }
    private void SelectTool_Click(object? sender, RoutedEventArgs e) => SetTool(EditorTool.Select);
    private void BrushTool_Click(object? sender, RoutedEventArgs e) => SetTool(EditorTool.Brush);
    private void TerrainTool_Click(object? sender, RoutedEventArgs e) => ToggleTool(EditorTool.Terrain);
    private void SculptTool_Click(object? sender, RoutedEventArgs e) => ToggleTool(EditorTool.Sculpt);
    private void FaceTool_Click(object? sender, RoutedEventArgs e) => ToggleTool(EditorTool.Face);
    private void VertexTool_Click(object? sender, RoutedEventArgs e) => ToggleTool(EditorTool.Vertex);
    private void ClipTool_Click(object? sender, RoutedEventArgs e) => ToggleTool(EditorTool.Clip);
    private void ToggleTool(EditorTool tool) => SetTool(_session.Tool == tool ? EditorTool.Select : tool);
    private void ActivateTool(EditorTool tool)
    {
        if (_session.Tool != tool || _session.HasPlacement || Workspace.Camera.FoliagePaintingEnabled ||
            Workspace.Camera.MistPaintingEnabled) SetTool(tool);
    }
    private void Undo_Click(object? sender, RoutedEventArgs e) { FinishGestures(); _session.Undo(); }
    private void Redo_Click(object? sender, RoutedEventArgs e) { FinishGestures(); _session.Redo(); }
    private async void Duplicate_Click(object? sender, RoutedEventArgs e)
    {
        FinishGestures();
        try { SelectionEditing.Duplicate(_session); }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        { await _dialogs.MessageAsync("Duplicate selection", exception.Message); }
    }
    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        FinishGestures();
        try { SelectionEditing.Delete(_session); }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        { await _dialogs.MessageAsync("Delete selection", exception.Message); }
    }
    private void World_Click(object? sender, RoutedEventArgs e)
    {
        FinishGestures();
        _session.Select(_session.Document.World);
        Inspector.ShowEntity();
    }
    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();
    private void FrameAll_Click(object? sender, RoutedEventArgs e) => FrameAll();
    private void TransformMode_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updatingControls || TransformCombo.SelectedIndex < 0) return;
        var mode = (TransformMode)TransformCombo.SelectedIndex;
        FinishGestures();
        _session.TransformMode = mode;
        if (_session.Tool is not (EditorTool.Select or EditorTool.Vertex)) SetTool(EditorTool.Select);
        else _session.Refresh();
        SetStatus($"{mode}: drag the colored handles or enter values in Transform. Escape cancels a drag.");
    }
    private void ClipMode_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updatingControls || ClipCombo.SelectedIndex < 0) return;
        var mode = (ClipMode)ClipCombo.SelectedIndex;
        FinishGestures();
        _session.ClipMode = mode;
        _session.Refresh();
    }
    private void FrameSelection_Click(object? sender, RoutedEventArgs e)
    {
        FinishGestures();
        Workspace.Camera.FrameSelection();
        foreach (var view in Workspace.GridViews) view.FrameSelection();
    }

    private void ApplyClip_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        if (!Workspace.GridViews.Any(view => view.CommitClip()))
            SetStatus("Select brushes, choose Clip and drag a clip line in a grid view first.");
    }
    private void CancelClip_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        foreach (var view in Workspace.GridViews) view.CancelGesture();
        SetStatus("Clip preview cancelled.");
    }
    private void RefreshClipControls()
    {
        if (!_ready) return;
        bool ready = Workspace.GridViews.Any(view => view.HasClipPreview);
        ApplyClipButton.IsEnabled = CancelClipButton.IsEnabled = ready;
        ClipHint.Text = ready ? "Preview ready - Enter applies - Esc cancels" : "Drag a clip line in a grid view";
    }
    private void FrameAll()
    {
        FinishGestures();
        Workspace.Camera.FrameAll();
        foreach (var view in Workspace.GridViews) view.FrameAll();
    }

    private void FrameLoadedMap()
    {
        Workspace.SetRecoveredPreview(_session.IsRecoveredMap);
        if (!_session.IsRecoveredMap)
        {
            FrameAll();
            return;
        }
        Vector3? minimum = null, maximum = null;
        foreach (MapEntity entity in _session.Document.Entities)
        {
            if (entity.ClassName != "mp_dm_spawn" || !entity.TryGetOrigin(out Vector3 origin)) continue;
            minimum = minimum is { } min ? Vector3.Min(min, origin) : origin;
            maximum = maximum is { } max ? Vector3.Max(max, origin) : origin;
        }
        if (minimum is { } lower && maximum is { } upper)
        {
            FinishGestures();
            var padding = new Vector3(256, 256, 128);
            Workspace.Camera.FrameBounds(lower - padding, upper + padding);
            foreach (var view in Workspace.GridViews) view.FrameBounds(lower - padding, upper + padding);
        }
        else FrameAll();
    }

    private void RefreshLayoutControls()
    {
        if (!_ready) return;
        Workspace.SetInspectorVisible(_inspectorVisible);
        FourViewsMenu.IsChecked = Workspace.FourViews;
        TwoViewsMenu.IsChecked = !Workspace.FourViews;
        FourViewsButton.IsChecked = Workspace.FourViews;
        MaximizeButton.IsChecked = Workspace.IsMaximized;
        MaterialsButton.IsChecked = Workspace.MaterialsVisible && !Workspace.IsMaximized;
        InspectorButton.IsChecked = Inspector.IsVisible;
    }

    private void WorkspacePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput || sender is not MenuItem { Tag: string name } ||
            !Enum.TryParse(name, out WorkspacePreset preset) || preset == _settings.Workspace) return;
        _inspectorByWorkspace[_settings.Workspace] = _inspectorVisible;
        _settings.Workspace = preset;
        ApplyWorkspace(preset);
        Workspace.FocusActiveView();
        if (!_settings.Save()) SetStatus("Workspace switched. Radiant could not save this preference.");
    }

    private void ApplyWorkspace(WorkspacePreset preset)
    {
        bool simple = preset == WorkspacePreset.Simple;
        SimpleWorkspaceMenu.IsChecked = simple;
        Cod4WorkspaceMenu.IsChecked = preset == WorkspacePreset.Cod4Style;
        AdvancedWorkspaceMenu.IsChecked = preset == WorkspacePreset.Advanced;
        Classes.Set("simpleWorkspace", simple);
        SimpleTools.IsVisible = SimpleCommands.IsVisible = simple;
        DetailedCommands.IsVisible = !simple;
        Inspector.UseNamedSections(simple, _session);
        _inspectorVisible = _inspectorByWorkspace.GetValueOrDefault(preset, preset != WorkspacePreset.Cod4Style);
        Workspace.SetWorkspace(preset);
        RefreshLayoutControls();
    }

    private void ChooseMaterial_Click(object? sender, RoutedEventArgs e) => ShowMaterialPicker();

    private void ShowMaterialPicker()
    {
        Workspace.ShowMaterials();
        Workspace.Materials.FocusMaterialSearch();
    }

    private void PickTool_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name } && Enum.TryParse(name, out EditorTool tool)) SetTool(tool);
    }

    private void FourViews_Click(object? sender, RoutedEventArgs e) => Workspace.SetFourViews(FourViewsButton.IsChecked == true);
    private void TwoViews_Click(object? sender, RoutedEventArgs e) => Workspace.SetFourViews(false);
    private void FourViewsMenu_Click(object? sender, RoutedEventArgs e) => Workspace.SetFourViews(true);
    private void Maximize_Click(object? sender, RoutedEventArgs e) => Workspace.ToggleMaximize();
    private void Materials_Click(object? sender, RoutedEventArgs e) => Workspace.ToggleMaterials();
    private void Models_Click(object? sender, RoutedEventArgs e) => Workspace.ShowModels();
    private void Weapons_Click(object? sender, RoutedEventArgs e) => Workspace.ShowWeapons();
    private void Console_Click(object? sender, RoutedEventArgs e) => Workspace.ShowConsole();
    private void Painter_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput || _painterHoldOpened)
        {
            _painterHoldOpened = false;
            RefreshPainterToolState();
            return;
        }
        if (PainterButton.IsChecked != true) StopPainters();
        else if (_mistModeSelected) StartMistPainting();
        else Inspector.Painter.StartPainting(Workspace.Models.SelectedModel);
        RefreshPainterToolState();
        ShowInspectorSection(Inspector.ShowPainter);
    }
    private void Prefabs_Click(object? sender, RoutedEventArgs e) => Workspace.ShowPrefabs();
    private void Geometry_Click(object? sender, RoutedEventArgs e) => ShowInspectorSection(Inspector.ShowGeometry);
    private void Bridge_Click(object? sender, RoutedEventArgs e) => ShowInspectorSection(Inspector.ShowBridge);
    private void Gameplay_Click(object? sender, RoutedEventArgs e) => ShowInspectorSection(Inspector.ShowEntity);
    private void Organization_Click(object? sender, RoutedEventArgs e) => ShowInspectorSection(Inspector.ShowOrganization);

    private void ShowInspectorSection(Action show)
    {
        if (_dialogs.BlocksInput) return;
        FinishGestures();
        _inspectorVisible = true;
        if (Workspace.IsMaximized) Workspace.ToggleMaximize();
        RefreshLayoutControls();
        show();
    }

    private void Environment_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        FinishGestures();
        _inspectorVisible = true;
        if (Workspace.IsMaximized) Workspace.ToggleMaximize();
        RefreshLayoutControls();
        Inspector.ShowEnvironment();
    }

    private void Inspector_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        FinishGestures();
        _inspectorVisible = Workspace.IsMaximized || !_inspectorVisible;
        if (Workspace.IsMaximized) Workspace.ToggleMaximize();
        RefreshLayoutControls();
        Workspace.FocusActiveView();
    }

    private void Plane_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name } && Enum.TryParse(name, out OrthoPlane plane)) Workspace.ShowGrid(plane);
    }

    private void Grid_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || GridCombo.SelectedItem is not string value) return;
        FinishGestures();
        _session.GridSize = float.Parse(value, CultureInfo.InvariantCulture);
        BaseValue.Increment = DepthValue.Increment = (decimal)_session.GridSize;
        _session.Refresh();
        SetStatus($"Grid: {value} - [ decreases - ] increases");
    }
    private void ToolSettings_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_ready) return;
        FinishGestures();
        _session.BrushBottom = (float)(BaseValue.Value ?? 0);
        _session.BrushHeight = (float)(DepthValue.Value ?? 64);
        _session.Refresh();
    }
    private void Light_Click(object? sender, RoutedEventArgs e) => AddEntity("light");
    private void Player_Click(object? sender, RoutedEventArgs e) => AddEntity("info_player_start");
    private void AddEntity(string className)
    {
        FinishGestures();
        GameplayEntityEditing.Place(_session, className,
            new System.Numerics.Vector3(0, 0, _session.BrushBottom + _session.BrushHeight));
        Inspector.ShowEntity();
    }

    private async void New_Click(object? sender, RoutedEventArgs e) => await _files.NewAsync();
    private async void Open_Click(object? sender, RoutedEventArgs e) => await _files.OpenAsync();
    private async void Save_Click(object? sender, RoutedEventArgs e) => await _files.SaveAsync(false);
    private async void SaveAs_Click(object? sender, RoutedEventArgs e) => await _files.SaveAsync(true);

    private async void Help_Click(object? sender, RoutedEventArgs e) =>
        await _dialogs.ShowModalAsync(() => new ControlsWindow().ShowDialog<object?>(this));

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_dialogs.BlocksInput || e.Handled) return;
        if (Workspace.Camera.GlassShatterActive)
        {
            if (e.Key == Key.Escape)
            {
                Workspace.Camera.StopGlassShatter();
                e.Handled = true;
                return;
            }
            if (Workspace.Camera.PhysicsContextMenuOpen) return;
            if (e.Key == Key.Tab || e.Source is Control shatterControl &&
                IsButtonInput(shatterControl) && (e.Key is Key.Space or Key.Enter)) return;
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 &&
                Workspace.Camera.HandleNavigationKeyDown(e)) return;
            Workspace.Camera.StopGlassShatter();
        }
        if (Workspace.Camera.PhysicsPlacementActive)
        {
            if (Workspace.Camera.PhysicsContextMenuOpen) return;
            if (e.Key == Key.Escape)
            {
                Workspace.Camera.StopPhysicsPlacement();
                Workspace.Camera.StopGlassShatter();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab || e.Source is Control placementControl &&
                IsButtonInput(placementControl) && (e.Key is Key.Space or Key.Enter)) return;
            if (e.Source is Control input && IsTextEntry(input))
            {
                Workspace.Camera.StopPhysicsPlacement();
                Workspace.Camera.StopGlassShatter();
                return;
            }
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
            {
                if (Workspace.Camera.HandleNavigationKeyDown(e)) return;
                e.Handled = true;
                return;
            }
            Workspace.Camera.StopPhysicsPlacement();
            Workspace.Camera.StopGlassShatter();
        }
        if (Workspace.Camera.WalkMode)
        {
            if (Workspace.Camera.HandleNavigationKeyDown(e)) return;
            if (!Workspace.Camera.IsFocused) Workspace.Camera.StopWalk();
        }
        if (_previewBspPath is not null)
        {
            if (e.Key == Key.Escape)
            {
                ReturnToSource_Click(this, e);
                e.Handled = true;
            }
            else if (Workspace.Camera.HandleNavigationKeyDown(e)) return;
            else if (e.KeyModifiers != KeyModifiers.None || e.Key is Key.Delete or Key.Back or Key.Space)
                e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _session.HasPlacement)
        {
            _session.CancelPlacement();
            SetStatus("Placement cancelled.");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (Workspace.Camera.FoliagePaintingEnabled || Workspace.Camera.MistPaintingEnabled))
        {
            Workspace.Camera.FinishGesture(cancel: true);
            StopPainters();
            SetStatus("Painter stroke cancelled.");
            e.Handled = true;
            return;
        }
        if (Workspace.Camera.HandleNavigationKeyDown(e)) return;
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (command && e.Key is Key.N or Key.O or Key.S)
        {
            e.Handled = true;
            if (e.Key == Key.N) New_Click(this, e);
            else if (e.Key == Key.O) Open_Click(this, e);
            else if (shift) SaveAs_Click(this, e);
            else Save_Click(this, e);
            return;
        }
        if (e.Source is Control focused && IsTextEntry(focused)) return;
        if (command && e.Key == Key.Space) { Workspace.ToggleMaximize(); e.Handled = true; return; }
        if (command && e.Key == Key.Tab) { Workspace.CyclePlane(); e.Handled = true; return; }
        if (command && !shift && e.Key == Key.Z) { Undo_Click(this, e); e.Handled = true; return; }
        if (command && (shift && e.Key == Key.Z || !shift && e.Key == Key.Y)) { Redo_Click(this, e); e.Handled = true; return; }
        if (command || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        if (e.Key == Key.Space && e.Source is Control source && IsButtonInput(source)) return;
        switch (e.Key)
        {
            case Key.Q: ActivateTool(EditorTool.Brush); break;
            case Key.T: ActivateTool(EditorTool.Terrain); break;
            case Key.V: ActivateTool(EditorTool.Sculpt); break;
            case Key.S: ActivateTool(EditorTool.Face); break;
            case Key.E: ActivateTool(EditorTool.Vertex); break;
            case Key.X: ActivateTool(EditorTool.Clip); break;
            case Key.F: Filters_Click(this, e); break;
            case Key.M: Statistics_Click(this, e); break;
            case Key.End: FrameSelection_Click(this, e); break;
            case Key.OemOpenBrackets: ChangeGrid(-1); break;
            case Key.OemCloseBrackets: ChangeGrid(1); break;
            case Key.D1: GridCombo.SelectedItem = "1"; break;
            case Key.D2: GridCombo.SelectedItem = "2"; break;
            case Key.D3: GridCombo.SelectedItem = "4"; break;
            case Key.D4: GridCombo.SelectedItem = "8"; break;
            case Key.D5: GridCombo.SelectedItem = "16"; break;
            case Key.D6: GridCombo.SelectedItem = "32"; break;
            case Key.D7: GridCombo.SelectedItem = "64"; break;
            case Key.D8: GridCombo.SelectedItem = "256"; break;
            case Key.D9: GridCombo.SelectedItem = "512"; break;
            case Key.Escape:
                if (Workspace.Camera.HasPointerGesture || Workspace.GridViews.Any(view => view.HasActiveGesture)) return;
                if (_session.Tool == EditorTool.Select && _session.SelectionVolumeMode == SelectionVolumeMode.None)
                    _session.Select(null);
                SetTool(EditorTool.Select);
                break;
            case Key.Delete: case Key.Back: Delete_Click(this, e); break;
            case Key.Space: Duplicate_Click(this, e); break;
            default: return;
        }
        e.Handled = true;
    }
    private static bool IsTextEntry(Control control)
    {
        for (Control? current = control; current is not null; current = current.Parent as Control)
            if (current is TextBox or NumericUpDown or ComboBox) return true;
        return false;
    }
    private static bool IsButtonInput(Control control)
    {
        for (Control? current = control; current is not null; current = current.Parent as Control)
            if (current is Button or Slider) return true;
        return false;
    }
}
