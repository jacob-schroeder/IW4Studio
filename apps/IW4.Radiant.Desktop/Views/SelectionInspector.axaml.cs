using System.Globalization;
using System.Numerics;
using Avalonia.Controls;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Viewports.Orthographic;

namespace IW4.Radiant.Desktop.Views;

public partial class SelectionInspector : UserControl
{
    private MapDocument? _listedDocument;
    private int _listedEntityCount;
    private object[] _shownSelection = [];
    private MapEntity? _shownEntity;
    private bool _updating;

    public SelectionInspector()
    {
        InitializeComponent();
        SectionPicker.ItemsSource = InspectorTabs.Items.OfType<TabItem>()
            .Select(Avalonia.Automation.AutomationProperties.GetName).ToArray();
        SectionPicker.Bind(ComboBox.SelectedIndexProperty, new Avalonia.Data.Binding(nameof(TabControl.SelectedIndex))
        {
            Source = InspectorTabs,
            Mode = Avalonia.Data.BindingMode.TwoWay
        });
        BrushType.ItemsSource = Enum.GetValues<BrushKind>().Select(kind => new ComboBoxItem
        {
            Content = kind switch
            {
                BrushKind.NonColliding => "Non Collide",
                BrushKind.PlayerClip => "Player Clip",
                BrushKind.WeaponClip => "Weapon Clip",
                BrushKind.BreakableGlass => "Breakable Glass",
                _ => kind.ToString()
            },
            Tag = kind
        }).ToArray();
    }

    internal void UseNamedSections(bool enabled, EditorSession session)
    {
        SectionPicker.IsVisible = enabled;
        InspectorTabs.Classes.Set("namedSections", enabled);
        BoundsTitle.Text = enabled ? "Position & size" : "Bounds";
        BoundsOriginLabel.Text = enabled ? "Position" : "Min";
        AdvancedSelectionFields.IsExpanded = !enabled;
        if (enabled && session.Tool == EditorTool.Select) ShowSelectionSection(session.Selection.Active);
        _updating = true;
        try { ShowSimpleBrushFields(session); }
        finally { _updating = false; }
    }
    internal DestructiblePreviewPanel Destructibles => DestructiblePreview;
    internal event Action<string>? PlacementRequested;
    internal event Action? ModelBrowserRequested;
    internal event Action? PrefabBrowserRequested;
    internal event Action<string, bool>? FxSoundBrowserRequested;
    internal event Action<string, bool>? FxSoundPreviewRequested;
    internal event Action? WaterAppearanceRequested;
    internal event Action? CompleteWaterVolumeRequested;
    internal event Action? FogSettingsRequested;
    internal event Action? FilmSettingsRequested;
    internal event Action? MaterialBrowserRequested;
    internal event Action<BrushKind>? BrushKindRequested;
    internal event Action<string, IReadOnlyList<MapBrush>, BrushFaceSelection?>? BrushToolMaterialRequested;

    private void FogSettings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        FogSettingsRequested?.Invoke();

    private void FilmSettings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        FilmSettingsRequested?.Invoke();

    internal void ShowTool(EditorTool tool)
    {
        if (IsKeyboardFocusWithin) return;
        InspectorTabs.SelectedItem = tool switch
        {
            EditorTool.Face => SurfaceTab,
            EditorTool.Terrain or EditorTool.Sculpt => TerrainTab,
            _ => SelectionTab
        };
    }

    internal void ShowEntity()
    {
        InspectorTabs.SelectedItem = EntityTab;
        PropertiesExpander.IsExpanded = true;
    }

    internal void ShowDestructiblePreview()
    {
        InspectorTabs.SelectedItem = EntityTab;
        DestructiblePreviewExpander.IsExpanded = true;
    }

    internal void ShowEnvironment() => InspectorTabs.SelectedItem = EnvironmentTab;
    internal void ShowWater()
    {
        InspectorTabs.SelectedItem = SurfaceTab;
        SurfaceScroll.Offset = default;
    }
    internal void ShowPainter() => InspectorTabs.SelectedItem = PainterTab;
    internal void SetPainterMode(bool mist)
    {
        Painter.IsVisible = !mist;
        MistPainter.IsVisible = mist;
    }
    internal void ShowGeometry() => InspectorTabs.SelectedItem = GeometryTab;
    internal void ShowBridge()
    {
        ShowGeometry();
        Geometry.ShowBridge();
    }
    internal void ShowOrganization() => InspectorTabs.SelectedItem = OrganizationTab;
    internal void ReleaseImages() => Skies.ReleaseImages();

    internal void InitializeActions(EditorSession session, EditorDialogs dialogs, Action finishGestures, MaterialBrowser materials,
        Func<string, MaterialSource?> resolveMaterial, Func<OrthoPlane> editPlane,
        Func<string, bool> supportsAlpha, Func<string, bool> supportsVertexColor, Action<string> setStatus,
        Func<bool> authoredPreviewAvailable, Action enablePreviewLighting)
    {
        Transforms.InitializeActions(session, dialogs, finishGestures);
        Surfaces.InitializeActions(session, dialogs, finishGestures, resolveMaterial, setStatus);
        Surfaces.WaterAppearanceRequested += () => WaterAppearanceRequested?.Invoke();
        Surfaces.CompleteWaterVolumeRequested += () => CompleteWaterVolumeRequested?.Invoke();
        Lights.InitializeActions(session, dialogs, finishGestures, authoredPreviewAvailable, enablePreviewLighting);
        Terrain.InitializeActions(session, dialogs, finishGestures, setStatus);
        Sunlight.InitializeActions(session, dialogs, finishGestures);
        StageLighting.InitializeActions(session, dialogs, finishGestures, stage: true);
        Skies.InitializeActions(session, dialogs, finishGestures, materials);
        Geometry.InitializeActions(session, dialogs, finishGestures, editPlane, setStatus);
        Organization.InitializeActions(session, dialogs, finishGestures);
        Gameplay.InitializeActions(session, dialogs, finishGestures);
        Gameplay.PlacementRequested += name => PlacementRequested?.Invoke(name);
        Gameplay.ModelBrowserRequested += () => ModelBrowserRequested?.Invoke();
        Gameplay.PrefabBrowserRequested += () => PrefabBrowserRequested?.Invoke();
        RuntimePhysicsCheckBox.Click += async (_, _) =>
        {
            if (_updating || dialogs.BlocksInput || session.Selection.Count != 1 ||
                session.Selection.Active is not MapEntity entity) return;
            try
            {
                finishGestures();
                RuntimePhysicsEditing.Set(session, entity, RuntimePhysicsCheckBox.IsChecked == true);
            }
            catch (ArgumentException exception)
            { await dialogs.MessageAsync("Runtime physics", exception.Message); }
            finally { ShowRuntimePhysics(session, session.Selection.Active as MapEntity); }
        };
        BrowseFxSoundButton.Click += (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity ||
                entity.ClassName != "fx_origin") return;
            bool isSound = entity.Properties.GetValueOrDefault("is_sound") == "1";
            FxSoundBrowserRequested?.Invoke(
                entity.Properties.GetValueOrDefault(isSound ? "soundalias" : "fx", ""), isSound);
        };
        PreviewFxSoundButton.Click += (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity ||
                entity.ClassName != "fx_origin") return;
            bool isSound = entity.Properties.GetValueOrDefault("is_sound") == "1";
            FxSoundPreviewRequested?.Invoke(
                entity.Properties.GetValueOrDefault(isSound ? "soundalias" : "fx", ""), isSound);
        };
        ApplyFxSoundButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity) return;
            try
            {
                finishGestures();
                GameplayEntityEditing.SetFxSoundReference(session, entity, FxSoundName.Text ?? "");
            }
            catch (ArgumentException exception) { await dialogs.MessageAsync("FX / sound reference", exception.Message); }
        };
        FxPlaybackMode.SelectionChanged += (_, _) => ShowFxPlaybackMode();
        ApplyFxPlaybackButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity) return;
            try
            {
                finishGestures();
                GameplayEntityEditing.SetFxPlayback(session, entity, FxPlaybackMode.SelectedIndex == 1,
                    FxStartDelay.Text ?? "", FxTriggerKey.Text ?? "");
            }
            catch (ArgumentException exception) { await dialogs.MessageAsync("FX playback", exception.Message); }
        };
        ApplySoundSettingsButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity) return;
            try
            {
                float? volume = ReadSoundNumber(SoundVolume, "Volume", 0, 100) / 100;
                float? pitch = ReadSoundNumber(SoundPitch, "Pitch", 0.5f, 2);
                float? inner = ReadSoundNumber(SoundDistanceMin, "Inner hearing range", 0, null);
                float? outer = ReadSoundNumber(SoundDistanceMax, "Outer hearing range", 0, null);
                if (inner is not null && outer is not null && outer <= inner)
                    throw new ArgumentException("Outer hearing range must exceed inner hearing range.");
                var settings = new SoundEmitterSettings
                {
                    HasPlaybackOverride = true,
                    Looping = SoundPlaybackMode.SelectedIndex != 1,
                    Volume = volume, Pitch = pitch, DistanceMin = inner, DistanceMax = outer,
                    Channel = (SoundChannel.SelectedItem as ComboBoxItem)?.Tag is byte channel ? channel : null
                };
                finishGestures();
                GameplayEntityEditing.SetSoundEmitterSettings(session, entity, settings);
                ShowSoundSettings(SoundEmitterSettings.Read(entity));
                SoundSettingsError.IsVisible = false;
            }
            catch (ArgumentException exception) { await dialogs.MessageAsync("Sound settings", exception.Message); }
        };
        ResetSoundSettingsButton.Click += (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity ||
                entity.ClassName != "fx_origin" || entity.Properties.GetValueOrDefault("is_sound") != "1") return;
            var settings = new SoundEmitterSettings();
            finishGestures();
            GameplayEntityEditing.SetSoundEmitterSettings(session, entity, settings);
            ShowSoundSettings(SoundEmitterSettings.Read(entity));
            SoundSettingsError.IsVisible = false;
        };
        TerrainPaint.InitializeActions(session, dialogs, finishGestures, supportsAlpha, supportsVertexColor);
        Decals.InitializeActions(session, dialogs, finishGestures, supportsAlpha);
        Sunlight.EditSourceRequested += () =>
        {
            finishGestures();
            session.Select(session.Document.World);
            InspectorTabs.SelectedItem = EntityTab;
            PropertiesExpander.IsExpanded = true;
        };
        StageLighting.EditSourceRequested += () => PropertiesExpander.IsExpanded = true;
        WorldButton.Click += (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            finishGestures();
            session.Select(session.Document.World);
        };
        EntityList.SelectionChanged += (_, _) => SelectEntity(session, dialogs, finishGestures);
        ApplyBoundsButton.Click += async (_, _) => await ApplyBoundsAsync(session, dialogs, finishGestures);
        BrowseBrushMaterialButton.Click += (_, _) =>
        {
            if (!dialogs.BlocksInput && SelectedBrushes(session).Length != 0)
                MaterialBrowserRequested?.Invoke();
        };
        BrushType.SelectionChanged += (_, _) =>
        {
            if (_updating || dialogs.BlocksInput ||
                BrushType.SelectedItem is not ComboBoxItem { Tag: BrushKind kind }) return;
            MapBrush[] brushes = SelectedBrushes(session);
            if (brushes.Length == 0) return;
            // The glass command can be cancelled. Display the authored value until the edit completes.
            _updating = true;
            try { ShowSimpleBrushFields(session); }
            finally { _updating = false; }
            string? toolMaterial = kind switch
            {
                BrushKind.PlayerClip => ClipBrushMaterial.PlayerClip,
                BrushKind.WeaponClip => ClipBrushMaterial.WeaponClip,
                BrushKind.Ladder => ClipBrushMaterial.Ladder,
                _ => null
            };
            if (toolMaterial is not null) BrushToolMaterialRequested?.Invoke(toolMaterial, brushes, null);
            else BrushKindRequested?.Invoke(kind);
        };
        BrushLightingValue.SelectionChanged += (_, _) =>
        {
            if (_updating || dialogs.BlocksInput || BrushLightingValue.SelectedIndex is not (0 or 1)) return;
            bool enabled = BrushLightingValue.SelectedIndex == 1;
            finishGestures();
            MapBrush[] brushes = SelectedBrushes(session)
                .Where(brush => ReadBrushLighting(brush) != enabled).ToArray();
            if (brushes.Length == 0) return;
            session.Edit(() =>
            {
                foreach (MapBrush brush in brushes) BrushLighting.Set(brush, enabled);
            });
        };
        ApplyPropertiesButton.Click += async (_, _) => await ApplyPropertiesAsync(session, dialogs, finishGestures);
        RevertBoundsButton.Click += (_, _) =>
        {
            if (!dialogs.BlocksInput) ShowBounds(session.SelectionBounds);
        };
        RevertPropertiesButton.Click += (_, _) =>
        {
            if (!dialogs.BlocksInput) ShowEntityProperties(session.Selection.Active as MapEntity);
        };
    }

    internal void RefreshSelection(EditorSession session)
    {
        _updating = true;
        try
        {
            bool changed = !_shownSelection.SequenceEqual(session.Selection.Items);
            _shownSelection = session.Selection.Items.ToArray();
            MapEntity? entity = session.Selection.Active as MapEntity;
            bool entityChanged = !ReferenceEquals(entity, _shownEntity);
            if (SectionPicker.IsVisible && changed && !IsKeyboardFocusWithin)
                ShowSelectionSection(session.Selection.Active);
            bool destructible = session.Selection.Count == 1 && entity is not null &&
                session.Document.Entities.Contains(entity) &&
                DestructiblePresets.Find(entity.Properties) is not null &&
                DestructiblePresets.HasDiscoveryName(entity);
            DestructiblePreviewExpander.IsVisible = destructible;
            if (entityChanged) Destructibles.SetState(destructible && entity is not null ? DestructiblePresets.Find(entity.Properties) : null,
                new DestructiblePreviewSettings(), false);
            SelectionText.Text = SelectionSummary(session);
            SelectionEmptyHint.IsVisible = session.Selection.Count == 0;
            SelectionEditingFields.IsVisible = session.Selection.Count != 0;
            PropertiesExpander.IsVisible = entity is not null;
            EntityEmptyHint.IsVisible = entity is null || entity.ClassName == "worldspawn";
            EntitySelectionInfo.IsVisible = entity is not null && session.Selection.Count > 1;
            bool wholeBrush = session.Selection.Count == 1 && session.Selection.Active is MapBrush;
            ApplyBoundsButton.IsEnabled = RevertBoundsButton.IsEnabled = wholeBrush;
            foreach (TextBox box in BoundsBoxes()) box.IsReadOnly = !wholeBrush;
            var selectionBounds = session.SelectionBounds;
            if (selectionBounds is null || changed || !BoundsInputFocused()) ShowBounds(selectionBounds);
            ShowSimpleBrushFields(session);
            ShowBrushLighting(session);
            ApplyPropertiesButton.IsEnabled = RevertPropertiesButton.IsEnabled = entity is not null;
            PropertiesBox.IsReadOnly = entity is null;
            if (entityChanged || !PropertiesBox.IsKeyboardFocusWithin)
                ShowEntityProperties(entity);
            ShowRuntimePhysics(session, entity);
            bool isFxSound = entity?.ClassName == "fx_origin";
            FxSoundExpander.IsVisible = isFxSound;
            if (isFxSound && entity is not null)
            {
                bool isSound = entity.Properties.GetValueOrDefault("is_sound") == "1";
                FxSoundExpander.Header = isSound ? "Sound" : "FX";
                FxSoundKind.Text = isSound ? "Sound alias - choose in Sounds" : "FX - exact source name";
                FxSoundName.IsReadOnly = isSound;
                ApplyFxSoundButton.IsVisible = !isSound;
                BrowseFxSoundButton.Content = isSound ? "Change sound…" : "Browse…";
                PreviewFxSoundButton.Content = isSound ? "Listen to selected marker" : "Preview selected marker";
                FxPlaybackPanel.IsVisible = !isSound;
                SoundSettingsPanel.IsVisible = isSound;
                if (entityChanged || !FxSoundName.IsKeyboardFocusWithin)
                    FxSoundName.Text = entity.Properties.GetValueOrDefault(isSound ? "soundalias" : "fx", "");
                if (isSound && (entityChanged || !SoundSettingsPanel.IsKeyboardFocusWithin))
                    ShowSoundSettings(entity);
                if (!isSound && (entityChanged || !FxPlaybackPanel.IsKeyboardFocusWithin))
                {
                    FxPlaybackMode.SelectedIndex = entity.Properties.GetValueOrDefault("fx_playback") == "script" ? 1 : 0;
                    FxStartDelay.Text = entity.Properties.GetValueOrDefault("fx_start_delay", "");
                    FxTriggerKey.Text = entity.Properties.GetValueOrDefault("fx_trigger_key", "");
                    ShowFxPlaybackMode();
                }
            }
            _shownEntity = entity;
            if (!ReferenceEquals(_listedDocument, session.Document) || _listedEntityCount != session.Document.Entities.Count)
            {
                EntityList.ItemsSource = session.Document.Entities.Select((item, index) =>
                    new ComboBoxItem
                    {
                        Content = EntityListLabel(item, index),
                        Tag = item
                    }).ToArray();
                _listedDocument = session.Document;
                _listedEntityCount = session.Document.Entities.Count;
            }
            if (EntityList.ItemsSource is ComboBoxItem[] entityItems)
            {
                for (int index = 0; index < entityItems.Length; index++)
                    if (entityItems[index].Tag is MapEntity listed)
                    {
                        entityItems[index].Content = EntityListLabel(listed, index);
                        entityItems[index].IsEnabled = ReferenceEquals(listed, session.Document.World) ||
                            session.Visibility.CanSelect(session.Document, listed);
                    }
                EntityList.SelectedItem = entityItems.FirstOrDefault(item => ReferenceEquals(item.Tag, entity));
            }
            Transforms.RefreshSelection(session);
            Surfaces.RefreshSelection(session);
            if (Surfaces.HasWaterSelection)
            {
                if (session.Selection.Count == 1 && session.Selection.Active is MapBrush brush)
                    SelectionText.Text = $"Water volume - {brush.Faces.Count} planes";
                if (changed && !IsKeyboardFocusWithin) ShowWater();
            }
            bool hadLightError = Lights.HasSourceError;
            Lights.RefreshSelection(session);
            if (Lights.HasSourceError && (entityChanged || !hadLightError)) PropertiesExpander.IsExpanded = true;
            Terrain.RefreshSelection(session);
            Geometry.RefreshSelection(session);
            Organization.RefreshSelection(session);
            Gameplay.RefreshSelection(session);
            TerrainPaint.RefreshSelection(session);
            Decals.RefreshSelection(session);
            Sunlight.RefreshWorld(session);
            StageLighting.RefreshStage(session, entity);
            Skies.RefreshSelection(session);
        }
        finally { _updating = false; }
    }

    private void ShowSelectionSection(object? item) =>
        InspectorTabs.SelectedItem = item switch
        {
            MapEntity => EntityTab,
            BrushFaceSelection => SurfaceTab,
            MapTerrain or TerrainVertexSelection => TerrainTab,
            _ => SelectionTab
        };

    private static MapBrush[] SelectedBrushes(EditorSession session) =>
        session.Selection.Count == 0 || session.Selection.Items.Any(item => EditorSelection.Owner(item) is not MapBrush)
            ? []
            : session.Selection.Items.Select(EditorSelection.Owner).OfType<MapBrush>().Distinct().ToArray();

    private void ShowSimpleBrushFields(EditorSession session)
    {
        SimpleBrushFields.IsVisible = SectionPicker.IsVisible && session.Selection.Count > 0 &&
            session.Selection.Items.All(item => item is MapBrush);
        if (!SimpleBrushFields.IsVisible) return;
        var brushes = session.Selection.Items.Cast<MapBrush>();

        string[] materials = brushes.SelectMany(brush => brush.Faces.Select(face => face.Material))
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        BrushMaterialName.Text = materials.Length switch
        {
            0 => "No material",
            1 => materials[0],
            _ => "Mixed materials"
        };
        ToolTip.SetTip(BrushMaterialName, materials.Length == 1 ? materials[0] : BrushMaterialName.Text);

        BrushKind[] kinds = brushes.Select(BrushContents.Read).Distinct().Take(2).ToArray();
        BrushType.SelectedItem = kinds.Length == 1
            ? BrushType.ItemsSource?.OfType<ComboBoxItem>().First(item => item.Tag is BrushKind kind && kind == kinds[0])
            : null;
        BrushTypeMixedHint.IsVisible = kinds.Length > 1;
    }

    private static bool? ReadBrushLighting(MapBrush brush)
    {
        try { return BrushLighting.Read(brush); }
        catch (InvalidDataException) { return null; }
    }

    private void ShowBrushLighting(EditorSession session)
    {
        MapBrush[] brushes = SelectedBrushes(session);
        BrushLightingFields.IsVisible = brushes.Length != 0;
        if (brushes.Length == 0)
        {
            BrushLightingValue.SelectedIndex = -1;
            BrushLightingMixedHint.IsVisible = false;
            return;
        }

        bool?[] values = brushes.Select(ReadBrushLighting).ToArray();
        bool invalid = values.Any(value => value is null);
        bool unresolved = invalid || values.Skip(1).Any(value => value != values[0]);
        BrushLightingValue.SelectedIndex = unresolved ? -1 : values[0] == true ? 1 : 0;
        BrushLightingMixedHint.Text = invalid
            ? "Invalid lighting attribute - choose 0 or 1 to replace it on selected brushes."
            : "Mixed values - choose 0 or 1 to apply to all selected brushes.";
        BrushLightingMixedHint.IsVisible = unresolved;
    }

    private void ShowRuntimePhysics(EditorSession session, MapEntity? entity)
    {
        RuntimePhysicsExpander.IsVisible = entity is not null && session.Selection.Count == 1 &&
            entity.ClassName is ("misc_model" or "dyn_model");
        if (!RuntimePhysicsExpander.IsVisible || entity is null) return;
        bool enabled = entity.ClassName == "dyn_model";
        RuntimePhysicsCheckBox.IsChecked = enabled;
        bool available = RuntimePhysicsEditing.CanSet(session, entity, !enabled, out string reason);
        RuntimePhysicsCheckBox.IsEnabled = available;
        RuntimePhysicsHint.Text = available
            ? enabled ? "Compiles as a runtime physics model. Uncheck to restore a static model."
                : "Uses the stock soccer_ball physics preset. Requires unit model scale and no owned primitives."
            : reason;
    }

    private void ShowFxPlaybackMode()
    {
        bool script = FxPlaybackMode.SelectedIndex == 1;
        FxStartDelay.IsVisible = FxStartDelayHint.IsVisible = !script;
        FxTriggerKey.IsVisible = FxTriggerHint.IsVisible = script;
    }

    private void ShowSoundSettings(SoundEmitterSettings settings)
    {
        SoundPlaybackMode.SelectedIndex = settings.Looping ? 0 : 1;
        SoundVolume.Text = SoundNumber(settings.Volume * 100);
        SoundPitch.Text = SoundNumber(settings.Pitch);
        SoundDistanceMin.Text = SoundNumber(settings.DistanceMin);
        SoundDistanceMax.Text = SoundNumber(settings.DistanceMax);
        var channels = new List<ComboBoxItem>
        {
            new() { Content = "Sound default" },
            new() { Content = "Auto (3)", Tag = (byte)3 },
            new() { Content = "Voice (24)", Tag = (byte)24 }
        };
        if (settings.Channel is { } channel && channel is not (3 or 24))
            channels.Add(new ComboBoxItem { Content = $"Channel {channel}", Tag = channel });
        SoundChannel.ItemsSource = channels;
        SoundChannel.SelectedItem = channels.First(item => Equals(item.Tag, settings.Channel));
    }

    private void ShowSoundSettings(MapEntity entity)
    {
        try
        {
            ShowSoundSettings(SoundEmitterSettings.Read(entity));
            SoundSettingsError.IsVisible = false;
        }
        catch (ArgumentException exception)
        {
            ShowSoundSettings(new SoundEmitterSettings());
            SoundPlaybackMode.SelectedIndex = entity.Properties.GetValueOrDefault("sound_playback") switch
            {
                "once" => 1, _ => 0
            };
            string volumeText = entity.Properties.GetValueOrDefault("sound_volume", "");
            SoundVolume.Text = float.TryParse(volumeText, NumberStyles.Float, CultureInfo.InvariantCulture, out float volume)
                ? (volume * 100).ToString("G9", CultureInfo.InvariantCulture) : volumeText;
            SoundPitch.Text = entity.Properties.GetValueOrDefault("sound_pitch", "");
            SoundDistanceMin.Text = entity.Properties.GetValueOrDefault("sound_distance_min", "");
            SoundDistanceMax.Text = entity.Properties.GetValueOrDefault("sound_distance_max", "");
            string channelText = entity.Properties.GetValueOrDefault("sound_channel", "");
            if (byte.TryParse(channelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte channel) && channel <= 63)
            {
                var channels = SoundChannel.ItemsSource?.OfType<ComboBoxItem>().ToList() ?? [];
                if (channels.All(item => !Equals(item.Tag, channel)))
                    channels.Add(new ComboBoxItem { Content = $"Channel {channel}", Tag = channel });
                SoundChannel.ItemsSource = channels;
                SoundChannel.SelectedItem = channels.First(item => Equals(item.Tag, channel));
            }
            SoundSettingsError.Text = exception.Message;
            SoundSettingsError.IsVisible = true;
        }
    }

    private static string SoundNumber(float? value) =>
        value?.ToString("G9", CultureInfo.InvariantCulture) ?? "";

    private static float? ReadSoundNumber(TextBox field, string label, float minimum, float? maximum)
    {
        string text = (field.Text ?? "").Trim();
        if (text.Length == 0) return null;
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
            !float.IsFinite(value) || value < minimum || maximum is { } limit && value > limit)
            throw new ArgumentException(maximum is { } max
                ? $"{label} must be a number from {minimum:G9} to {max:G9}."
                : $"{label} must be a nonnegative number.");
        return value;
    }

    private static string EntityListLabel(MapEntity entity, int index) =>
        $"{index}: {(NavigationEditing.IsNode(entity) || entity.ClassName == "fx_origin" ? Describe(entity) : entity.ClassName)}" +
        (entity.Properties.TryGetValue("targetname", out string? name) ? $" - {name}" : "");

    private static string SelectionSummary(EditorSession session)
    {
        EditorSelection selection = session.Selection;
        if (selection.Count == 0) return "No selection";
        if (selection.Count == 1) return Describe(selection.Active, session);
        string counts = string.Join(", ", selection.Items.GroupBy(item => item switch
        {
            MapBrush => "brush", MapTerrain => "patch",
            MapEntity entity when entity.ClassName == "fx_origin" =>
                entity.Properties.GetValueOrDefault("is_sound") == "1" ? "sound" : "effect",
            MapEntity => "entity",
            BrushFaceSelection => "face", BrushVertexSelection or TerrainVertexSelection => "vertex", _ => "item"
        }).Select(group => $"{group.Count()} " + (group.Count() == 1 ? group.Key : group.Key switch
        {
            "brush" => "brushes", "patch" => "patches", "entity" => "entities", "vertex" => "vertices", _ => group.Key + "s"
        })));
        return $"{selection.Count} selected - {counts}\nActive: {Describe(selection.Active, session)}";
    }

    private static string Describe(object? selected, EditorSession? session = null) => selected switch
    {
        MapBrush brush when session is not null => DescribeBrush(brush, session),
        MapTerrain terrain => $"{(terrain.IsCurve ? "Curve" : "Terrain")} - {terrain.Width} × {terrain.Height} {(terrain.IsCurve ? "controls" : "vertices")}\n{terrain.Material}",
        MapEntity entity when entity.ClassName == "fx_origin" &&
                              entity.Properties.GetValueOrDefault("is_sound") == "1" =>
            $"Sound - {entity.Properties.GetValueOrDefault("soundalias", "unassigned")}",
        MapEntity entity when entity.ClassName == "fx_origin" =>
            $"FX - {entity.Properties.GetValueOrDefault("fx", "unassigned")}",
        MapEntity entity when NavigationEditing.IsNode(entity) =>
            $"Navigation point - {entity.Properties["nav_id"]}",
        MapEntity entity => $"Entity - {entity.ClassName}",
        BrushFaceSelection face => $"Brush face {face.Brush.Faces.IndexOf(face.Face) + 1} - {face.Face.Material}",
        BrushVertexSelection vertex => FormattableString.Invariant($"Brush vertex - {vertex.Position.X:G6} / {vertex.Position.Y:G6} / {vertex.Position.Z:G6}"),
        TerrainVertexSelection vertex => $"Terrain vertex {vertex.Index} - {vertex.Terrain.Material}",
        _ => "No selection"
    };

    private static string DescribeBrush(MapBrush brush, EditorSession session)
    {
        bool portal = SpatialBrushMaterial.IsPortal(brush);
        string? name = portal ? SpatialBrushMaterial.Portal : brush.Faces.FirstOrDefault()?.Material;
        var owner = session.Visibility.BrushOwner(session.Document, brush);
        string identity = "Brush";
        if (name is not null && (portal || brush.Faces.All(face => face.Material == name)) &&
            MaterialSource.IsEditorOnlyMaterial(name, session.Scene.ResolveMaterial?.Invoke(name)))
            identity = $"{MaterialSource.ToolLabel(name)} - {name}";
        if (owner is not null && owner.ClassName != "worldspawn") identity = $"{owner.ClassName} - {identity}";
        return $"{identity} - {brush.Faces.Count} planes";
    }

    private TextBox[] BoundsBoxes() => [MinX, MinY, MinZ, SizeX, SizeY, SizeZ];
    private bool BoundsInputFocused() => BoundsBoxes().Any(box => box.IsKeyboardFocusWithin);

    private void ShowBounds((Vector3 Min, Vector3 Max)? selectionBounds)
    {
        if (selectionBounds is { } bounds)
        {
            SetVector(bounds.Min, MinX, MinY, MinZ);
            SetVector(bounds.Max - bounds.Min, SizeX, SizeY, SizeZ);
        }
        else
            foreach (TextBox box in BoundsBoxes()) box.Text = "";
    }

    private void ShowEntityProperties(MapEntity? entity) => PropertiesBox.Text = entity is not null
        ? string.Join('\n', entity.Properties.Select(pair => $"{pair.Key}={pair.Value}")) : "";

    private static void SetVector(Vector3 value, TextBox x, TextBox y, TextBox z)
    {
        x.Text = value.X.ToString("R", CultureInfo.InvariantCulture);
        y.Text = value.Y.ToString("R", CultureInfo.InvariantCulture);
        z.Text = value.Z.ToString("R", CultureInfo.InvariantCulture);
    }

    private static Vector3 ReadVector(TextBox x, TextBox y, TextBox z)
    {
        float Read(TextBox box)
        {
            if (!float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
                throw new ArgumentException("Enter finite numeric coordinates using a decimal point.");
            return value;
        }
        return new Vector3(Read(x), Read(y), Read(z));
    }

    private void SelectEntity(EditorSession session, EditorDialogs dialogs, Action finishGestures)
    {
        if (_updating || dialogs.BlocksInput || EntityList.SelectedItem is not ComboBoxItem { Tag: MapEntity entity }) return;
        int index = session.Document.Entities.IndexOf(entity);
        finishGestures();
        if ((uint)index < (uint)session.Document.Entities.Count) session.Select(session.Document.Entities[index]);
    }

    private async Task ApplyBoundsAsync(EditorSession session, EditorDialogs dialogs, Action finishGestures)
    {
        if (dialogs.BlocksInput) return;
        try
        {
            Vector3 min = ReadVector(MinX, MinY, MinZ), size = ReadVector(SizeX, SizeY, SizeZ), max = min + size;
            if (size.X <= 0 || size.Y <= 0 || size.Z <= 0 || !float.IsFinite(max.X) || !float.IsFinite(max.Y) || !float.IsFinite(max.Z))
                throw new ArgumentException("Brush dimensions must be positive and produce finite bounds.");
            finishGestures();
            if (session.Selection.Count != 1 || session.Selection.Active is not MapBrush brush) return;
            var before = brush.GetBounds();
            if (before.Min == min && before.Max - before.Min == size) return;
            session.Edit(() => brush.Resize(min, max, session.TextureLock));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException)
        { await dialogs.MessageAsync("Brush bounds", exception.Message); }
    }

    private async Task ApplyPropertiesAsync(EditorSession session, EditorDialogs dialogs, Action finishGestures)
    {
        if (dialogs.BlocksInput) return;
        try
        {
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in (PropertiesBox.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = line.IndexOf('=');
                if (equals < 1) throw new ArgumentException("Use one key=value pair per line.");
                string key = line[..equals].Trim(), value = line[(equals + 1)..].TrimEnd('\r');
                if (key.IndexOfAny(['\r', '\0']) >= 0 || value.IndexOfAny(['\r', '\0']) >= 0)
                    throw new ArgumentException("Entity properties cannot contain embedded line breaks or NUL characters.");
                if (key.Length == 0 || !properties.TryAdd(key, value)) throw new ArgumentException("Property names must be unique and nonempty.");
            }
            if (string.IsNullOrWhiteSpace(properties.GetValueOrDefault("classname"))) throw new ArgumentException("An entity needs a classname.");
            finishGestures();
            if (session.Selection.Active is not MapEntity entity) return;
            bool world = ReferenceEquals(entity, session.Document.World);
            if (world != (properties["classname"] == "worldspawn")) throw new ArgumentException("The map must retain its single worldspawn entity.");
            if (properties.Count == entity.Properties.Count && properties.All(pair => entity.Properties.GetValueOrDefault(pair.Key) == pair.Value)) return;
            session.Edit(() =>
            {
                if (entity.ClassName != properties["classname"])
                    GameplayEntityEditing.ApplyVolumeMaterial(entity.Brushes, properties["classname"]);
                entity.Properties.Clear();
                foreach (var pair in properties) entity.Properties.Add(pair.Key, pair.Value);
                _listedDocument = null;
            });
        }
        catch (ArgumentException exception) { await dialogs.MessageAsync("Entity properties", exception.Message); }
    }
}
