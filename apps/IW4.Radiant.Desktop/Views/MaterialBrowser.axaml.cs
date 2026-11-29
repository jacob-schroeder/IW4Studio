using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Views;

public partial class MaterialBrowser : UserControl
{
    private const int MaterialPageSize = 2000;
    private readonly Dictionary<string, MaterialThumbnail> _materials = new(StringComparer.Ordinal);
    private readonly AvaloniaList<MaterialThumbnail> _visibleMaterials = [];
    private HashSet<string> _usedMaterials = new(StringComparer.Ordinal);
    private HashSet<string> _authoredUsedMaterials = new(StringComparer.Ordinal);
    private bool _filtering;
    private Bitmap? _preview;
    private EditorDialogs? _dialogs;
    private EditorSession? _session;
    private Action<string>? _setStatus;
    private RadiantSettings? _settings;
    private bool _updatingCollections;
    private int _loadRevision;
    private Rect _tilesViewport;
    private bool _loadingTiles;
    private readonly Queue<MaterialThumbnail> _decodedTiles = new();
    private Task<MaterialSource[]>? _availableSkies;
    private string? _libraryRoot;
    private WorldMaterialLookup? _worldMaterials;
    private string? _mapPath;
    private readonly Dictionary<string, string> _unsavedMaterialChoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialThumbnail> _missingMaterials = new(StringComparer.Ordinal);
    private string[]? _toolMaterialNames;
    private int _materialPage;

    public MaterialBrowser()
    {
        InitializeComponent();
        AddBuiltInTools();
        BrowserHeader.SizeChanged += (_, change) =>
        {
            bool wide = change.NewSize.Width >= 960;
            if ((Grid.GetRow(FilterControls) == 0) != wide)
            {
                Grid.SetColumnSpan(SearchControls, wide ? 1 : 2);
                Grid.SetRow(FilterControls, wide ? 0 : 1);
                Grid.SetColumn(FilterControls, wide ? 1 : 0);
                Grid.SetColumnSpan(FilterControls, wide ? 1 : 2);
                FavoriteCollection.MaxWidth = wide ? 220 : double.PositiveInfinity;
                FilterControls.Margin = wide ? new Thickness(8, 0, 0, 0) : new Thickness(0, 4, 0, 0);
            }
            bool narrow = change.NewSize.Width < 820;
            bool veryNarrow = change.NewSize.Width < 430;
            if ((Grid.GetRow(ShelfSummary) == 1) == narrow &&
                (ActiveMaterialLabel.Text == "Active") == veryNarrow) return;
            ShelfFooter.ColumnDefinitions = new ColumnDefinitions(narrow ? "*,Auto,Auto,Auto,Auto" : "Auto,*,Auto,Auto,Auto");
            ShelfFooter.ColumnSpacing = veryNarrow ? 4 : 8;
            ActiveMaterialLabel.Text = veryNarrow ? "Active" : "Active material";
            ThumbnailSize.Width = veryNarrow ? 48 : 64;
            Grid.SetColumnSpan(ActiveMaterialIndicator, narrow ? 3 : 1);
            Grid.SetRow(ShelfSummary, narrow ? 1 : 0);
            Grid.SetColumn(ShelfSummary, narrow ? 0 : 1);
            Grid.SetColumnSpan(ShelfSummary, narrow ? 4 : 1);
            Grid.SetRow(ResolveVariantsButton, narrow ? 1 : 0);
            Grid.SetColumn(ResolveVariantsButton, narrow ? 4 : 2);
            Grid.SetRow(AuthoringInfo, narrow ? 2 : 1);
        };
    }

    private void AddBuiltInTools()
    {
        _toolMaterialNames = null;
        foreach (string name in MaterialSource.StockToolNames)
        {
            var source = new MaterialSource(name, "", false,
                IW4.Game.Assets.Material.MaterialSamplerState.None) { PreviewDefinitionAvailable = false };
            var assessment = AssessWorldMaterial(source);
            _materials.TryAdd(name, new MaterialThumbnail(source)
            {
                IsPreferredWorldMaterial = assessment.Preferred,
                WorldMaterialStatus = assessment.Status,
                WorldMaterialDetail = assessment.Detail
            });
        }
    }

    internal IEnumerable<string> ToolMaterialNames => _toolMaterialNames ??= _materials.Values
        .Where(item => item.Material.HasPreviewImage && item.IsAuthoringTool)
        .Select(item => item.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

    internal void InitializeActions(Window owner, EditorSession session, EditorDialogs dialogs,
        Action finishGestures, Action<string> setStatus, Func<string?> findBootstrapDirectory)
    {
        _dialogs = dialogs;
        _session = session;
        _setStatus = setStatus;
        _findBootstrapDirectory = findBootstrapDirectory;
        ShowSourceButton.Click += async (_, _) => await ShowSourceAsync();
        RefreshSourceButton.Click += async (_, _) => await RefreshSourceReadinessAsync();
        BrowseButton.Click += async (_, _) => await BrowseAsync(owner, session, dialogs, finishGestures, setStatus);
        MaterialFilter.TextChanged += (_, _) => FilterMaterials();
        PreviousMaterialsButton.Click += (_, _) => { _materialPage--; FilterMaterials(preservePage: true); };
        NextMaterialsButton.Click += (_, _) => { _materialPage++; FilterMaterials(preservePage: true); };
        ResolveVariantsButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            string[] names = AmbiguousUsedNames();
            if (names.Length == 0) return;
            string? authoredName = names.Length == 1 ? names[0] :
                await dialogs.ShowModalAsync(() => MaterialPickerDialog.ShowAsync(owner,
                    "Choose a map material name", names.Select(name =>
                        new MaterialPickerOption(name, ResolveMaterial(name), null)).ToArray(), null));
            if (authoredName is not null) await PromptForMaterialVariantAsync(authoredName, dialogs);
        };
        AuthoringToolsToggle.IsCheckedChanged += (_, _) => FilterMaterials();
        InUseToggle.IsCheckedChanged += (_, _) =>
        {
            if (InUseToggle.IsChecked == true) RefreshUsedMaterials(session);
            FilterMaterials();
        };
        session.Changed += (_, _) =>
        {
            if (!string.Equals(_mapPath, session.FilePath, StringComparison.Ordinal))
            {
                if (_mapPath is null && session.FilePath is not null && _settings is { } settings &&
                    _libraryRoot is { } root)
                {
                    foreach (var choice in _unsavedMaterialChoices)
                        SaveMaterialChoice(settings, session.FilePath, root, choice.Key, choice.Value);
                    if (_unsavedMaterialChoices.Count > 0) settings.Save();
                }
                _unsavedMaterialChoices.Clear();
                _mapPath = session.FilePath;
                RebuildWorldMaterials();
            }
            MaterialName.Text = session.Material.Length == 0 ? "None" : session.Material;
            if (InUseToggle.IsChecked == true && RefreshUsedMaterials(session)) FilterMaterials();
        };
        ThumbnailSize.ValueChanged += (_, _) => LoadVisibleThumbnails();
        Loaded += (_, _) => LoadVisibleThumbnails();
        MaterialList.SelectionChanged += (_, _) =>
        {
            if (!_filtering) PreviewMaterial(session);
        };
        MaterialList.AddHandler(InputElement.PointerReleasedEvent, OnMaterialPointerReleased,
            RoutingStrategies.Bubble, handledEventsToo: true);
        MaterialList.AddHandler(InputElement.KeyDownEvent, OnMaterialKeyDown,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        ManageFavoritesButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            string? selectedMaterial = (MaterialList.SelectedItem as MaterialThumbnail)?.Name;
            finishGestures();
            await ManageFavoritesAsync(owner, dialogs, selectedMaterial);
        };
        FindReplaceButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            finishGestures();
            await FindReplaceAsync(owner, session, dialogs, setStatus);
        };

        async void OnMaterialPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left || dialogs.BlocksInput ||
                e.Source is not Control { DataContext: MaterialThumbnail material } ||
                !ReferenceEquals(MaterialList.SelectedItem, material)) return;
            await ApplyMaterialAsync(session, dialogs, finishGestures, material);
        }

        async void OnMaterialKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Enter or Key.Space) || dialogs.BlocksInput ||
                MaterialList.SelectedItem is not MaterialThumbnail material) return;
            e.Handled = true;
            await ApplyMaterialAsync(session, dialogs, finishGestures, material);
        }
    }

    internal event Action? CatalogChanged;
    internal event Func<string, bool, Task>? FolderLoaded;
    internal string? LibraryRoot => _libraryRoot;
    internal void FocusMaterialSearch() => MaterialFilter.Focus();
    internal MaterialPickerOption[] AvailableMaterialOptions =>
        _materials.Values.Where(IsResolvedDefinition).Where(item => item.Material.IsBuiltInTool || item.Material.UsesBuiltInToolArtwork ||
                _libraryRoot is { } root && Directory.Exists(Path.Combine(root, "materials")) &&
                item.Material.PreviewDefinitionAvailable)
            .Select(item => new MaterialPickerOption(item.Name, item.Material, null)).ToArray();
    internal MaterialSource? ResolveMaterial(string name) =>
        _worldMaterials is { } lookup && lookup.Materials.TryGetValue(name, out MaterialSource? source) &&
        (source.PreviewDefinitionAvailable || source.IsEditorOnly || source.IsBuiltInTool ||
         source.UsesBuiltInToolArtwork || source.CatalogIssue is not null)
            ? source : null;

    private bool IsResolvedDefinition(MaterialThumbnail item) => _worldMaterials is null ||
        ReferenceEquals(_worldMaterials.Materials.GetValueOrDefault(item.Name), item.Material);
    internal Task<MaterialSource[]> GetAvailableSkiesAsync()
    {
        if (_availableSkies is not null) return _availableSkies;
        MaterialSource[] candidates = _materials.Values.Where(item => item.IsSky)
            .Select(item => item.Material).OrderBy(source => source.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return _availableSkies = Task.Run(() => candidates.Where(source =>
        {
            if (!source.HasPreviewImage) return false;
            using var preview = LoadThumbnail(source);
            return preview is not null;
        }).ToArray());
    }

    internal void InitializeFavorites(RadiantSettings settings)
    {
        _settings = settings;
        _mapPath = _session?.FilePath;
        RebuildWorldMaterials();
        FavoriteCollection.SelectionChanged += (_, _) =>
        {
            if (!_updatingCollections) FilterMaterials();
        };
        RefreshCollectionChoices(null);
    }

    private void RebuildWorldMaterials()
    {
        _missingMaterials.Clear();
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_mapPath is not null && _libraryRoot is not null && _settings is { } settings)
            foreach (MaterialResolutionChoice choice in settings.MaterialResolutionChoices.Where(choice =>
                         string.Equals(choice.MapPath, _mapPath, StringComparison.Ordinal) &&
                         string.Equals(choice.LibraryRoot, _libraryRoot, StringComparison.Ordinal)))
                choices[choice.AuthoredName] = choice.CanonicalName;
        if (_mapPath is null)
            foreach (var choice in _unsavedMaterialChoices)
                choices[choice.Key] = choice.Value;
        var catalog = _materials.ToDictionary(pair => pair.Key, pair => pair.Value.Material, StringComparer.Ordinal);
        _worldMaterials = WorldMaterialLookup.Create(catalog,
            _mapPath is null ? null : Path.GetFileNameWithoutExtension(_mapPath), choices);
        if (_session is { } session && InUseToggle.IsChecked == true)
            RefreshUsedMaterials(session);
        FilterMaterials();
        CatalogChanged?.Invoke();
    }

    private static void SaveMaterialChoice(RadiantSettings settings, string mapPath, string libraryRoot,
        string authoredName, string canonicalName)
    {
        settings.MaterialResolutionChoices.RemoveAll(choice =>
            string.Equals(choice.MapPath, mapPath, StringComparison.Ordinal) &&
            string.Equals(choice.LibraryRoot, libraryRoot, StringComparison.Ordinal) &&
            string.Equals(choice.AuthoredName, authoredName, StringComparison.Ordinal));
        settings.MaterialResolutionChoices.Add(new MaterialResolutionChoice
        {
            MapPath = mapPath, LibraryRoot = libraryRoot,
            AuthoredName = authoredName, CanonicalName = canonicalName
        });
    }

    private MaterialFavoriteCollection? ActiveFavoriteCollection()
    {
        int index = FavoriteCollection.SelectedIndex - 1;
        return _settings is { } settings && index >= 0 && index < settings.MaterialFavorites.Count
            ? settings.MaterialFavorites[index] : null;
    }

    private void RefreshCollectionChoices(MaterialFavoriteCollection? selected)
    {
        if (_settings is not { } settings) return;
        _updatingCollections = true;
        try
        {
            FavoriteCollection.ItemsSource = new[] { "All materials" }
                .Concat(settings.MaterialFavorites.Select(collection => collection.Name)).ToArray();
            int index = selected is null ? -1 : settings.MaterialFavorites.IndexOf(selected);
            FavoriteCollection.SelectedIndex = index + 1;
        }
        finally { _updatingCollections = false; }
        FilterMaterials();
    }

    private async Task ManageFavoritesAsync(Window owner, EditorDialogs dialogs, string? selectedMaterial)
    {
        if (dialogs.BlocksInput || _settings is not { } settings) return;
        var collections = new ComboBox { Width = 330 };
        var name = new TextBox { Width = 240, PlaceholderText = "Collection name" };
        var materials = new ListBox { Height = 165 };
        var unavailable = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var add = new Button { Content = "Add selected material", MinWidth = 138 };
        var remove = new Button { Content = "Remove saved material", MinWidth = 145 };
        var rename = new Button { Content = "Rename" };
        var delete = new Button { Content = "Delete collection" };
        var create = new Button { Content = "New collection" };
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "Material collections", Width = 560, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Collections keep exact material names across catalog changes." },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new TextBlock { Text = "Collection", VerticalAlignment = VerticalAlignment.Center }, collections } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { name, create, rename } },
                new TextBlock { Text = selectedMaterial is null
                    ? "Select a material thumbnail before opening this window to add it."
                    : $"Selected material: {selectedMaterial}", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { add, remove, delete } },
                materials, unavailable, status, close
            }
        };

        string[] shownNames = [];
        MaterialFavoriteCollection? pendingDelete = null;
        MaterialFavoriteCollection? SelectedCollection()
        {
            int index = collections.SelectedIndex;
            return index >= 0 && index < settings.MaterialFavorites.Count
                ? settings.MaterialFavorites[index] : null;
        }

        void RefreshMaterials()
        {
            MaterialFavoriteCollection? collection = SelectedCollection();
            shownNames = collection?.Materials.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
            materials.ItemsSource = shownNames.Select(value => _materials.TryGetValue(value, out var thumbnail) &&
                thumbnail.Preview is not null ? value : $"{value} · unavailable").ToArray();
            string[] missing = shownNames.Where(value => !_materials.TryGetValue(value, out var thumbnail) ||
                thumbnail.Preview is null).ToArray();
            unavailable.Text = missing.Length == 0 ? "" : $"{missing.Length} unavailable names are marked above.";
            add.IsEnabled = collection is not null && selectedMaterial is not null &&
                !collection.Materials.Contains(selectedMaterial, StringComparer.Ordinal);
            remove.IsEnabled = collection is not null && materials.SelectedIndex >= 0;
            rename.IsEnabled = delete.IsEnabled = collection is not null;
        }

        void RefreshCollections(MaterialFavoriteCollection? selected)
        {
            collections.ItemsSource = settings.MaterialFavorites.Select(collection => collection.Name).ToArray();
            collections.SelectedIndex = selected is null ? -1 : settings.MaterialFavorites.IndexOf(selected);
            RefreshMaterials();
        }

        void Save(string message)
        {
            status.Text = settings.Save() ? message : "Changes are in memory but could not be saved to user settings.";
        }

        bool TryName(MaterialFavoriteCollection? except, out string value)
        {
            string candidate = (name.Text ?? "").Trim();
            value = candidate;
            if (candidate.Length is 0 or > 64 || candidate.Equals("All materials", StringComparison.OrdinalIgnoreCase) ||
                settings.MaterialFavorites.Any(collection => !ReferenceEquals(collection, except) &&
                    collection.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            {
                status.Text = "Enter a unique collection name of 1–64 characters other than ‘All materials’.";
                return false;
            }
            return true;
        }

        collections.SelectionChanged += (_, _) =>
        {
            pendingDelete = null;
            status.Text = "";
            name.Text = SelectedCollection()?.Name ?? "";
            RefreshMaterials();
        };
        materials.SelectionChanged += (_, _) => remove.IsEnabled = SelectedCollection() is not null &&
            materials.SelectedIndex >= 0;
        create.Click += (_, _) =>
        {
            if (!TryName(null, out string value)) return;
            var collection = new MaterialFavoriteCollection { Name = value };
            settings.MaterialFavorites.Add(collection);
            RefreshCollections(collection);
            Save($"Created ‘{value}’.");
        };
        rename.Click += (_, _) =>
        {
            if (SelectedCollection() is not { } collection || !TryName(collection, out string value)) return;
            collection.Name = value;
            pendingDelete = null;
            RefreshCollections(collection);
            Save($"Renamed collection to ‘{value}’.");
        };
        delete.Click += (_, _) =>
        {
            if (SelectedCollection() is not { } collection) return;
            if (!ReferenceEquals(pendingDelete, collection))
            {
                pendingDelete = collection;
                status.Text = $"Click Delete collection again to remove ‘{collection.Name}’ and its saved names.";
                return;
            }
            settings.MaterialFavorites.Remove(collection);
            pendingDelete = null;
            RefreshCollections(null);
            Save("Deleted collection.");
        };
        add.Click += (_, _) =>
        {
            if (SelectedCollection() is not { } collection || selectedMaterial is null ||
                collection.Materials.Contains(selectedMaterial, StringComparer.Ordinal)) return;
            collection.Materials.Add(selectedMaterial);
            pendingDelete = null;
            RefreshMaterials();
            Save($"Saved ‘{selectedMaterial}’.");
        };
        remove.Click += (_, _) =>
        {
            int index = materials.SelectedIndex;
            if (SelectedCollection() is not { } collection ||
                index < 0 || index >= shownNames.Length) return;
            string removed = shownNames[index];
            collection.Materials.Remove(removed);
            pendingDelete = null;
            RefreshMaterials();
            Save($"Removed ‘{removed}’.");
        };
        close.Click += (_, _) => dialog.Close();
        RefreshCollections(ActiveFavoriteCollection());
        await dialogs.ShowModalAsync(() => dialog.ShowDialog<object?>(owner));
        RefreshCollectionChoices(SelectedCollection());
    }

    private async Task FindReplaceAsync(Window owner, EditorSession session, EditorDialogs dialogs,
        Action<string> setStatus)
    {
        string? selectedName = SurfaceEditing.GetFaces(session).FirstOrDefault()?.Face.Material ??
            session.Selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>().FirstOrDefault()?.Material;
        var from = new TextBox { Text = selectedName ?? session.Material, PlaceholderText = "Exact material name" };
        var to = new TextBox { PlaceholderText = "Replacement material name" };
        var chooseFrom = new Button { Content = "Choose from map…" };
        var chooseTo = new Button { Content = "Browse materials…" };
        var fromImage = new Image { Width = 72, Height = 72, Stretch = Stretch.Uniform };
        var toImage = new Image { Width = 72, Height = 72, Stretch = Stretch.Uniform };
        var fromPreviewInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var toPreviewInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var selectedOnly = new CheckBox { Content = "Selected surfaces only" };
        var count = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var replace = new Button { Content = "Replace", HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel" };
        var fromRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8 };
        fromRow.Children.Add(from);
        Grid.SetColumn(chooseFrom, 1);
        fromRow.Children.Add(chooseFrom);
        var toRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8 };
        toRow.Children.Add(to);
        Grid.SetColumn(chooseTo, 1);
        toRow.Children.Add(chooseTo);
        static StackPanel PreviewRow(Image image, TextBlock info) => new()
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                new Border { Width = 72, Height = 72, Classes = { "assetPreview" }, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Child = image },
                info
            }
        };
        var dialog = new Window
        {
            Title = "Find / replace materials", Width = 610, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 9,
            Children =
            {
                new TextBlock { Text = "Find material", FontWeight = FontWeight.SemiBold },
                fromRow, PreviewRow(fromImage, fromPreviewInfo),
                new TextBlock { Text = "Replace with", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) },
                toRow, PreviewRow(toImage, toPreviewInfo), selectedOnly, count, error,
                new TextBlock { Text = "Names match exactly, including case. Geometry and texture mapping are preserved; prefab source maps are unchanged.",
                    TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, replace } }
            }
        };
        dialog.Opened += (_, _) => (string.IsNullOrEmpty(from.Text) ? from : to).Focus();

        Bitmap? fromPreview = null, toPreview = null;
        void RefreshFromPreview()
        {
            fromImage.Source = null;
            fromPreview?.Dispose();
            fromPreview = LoadDialogPreview(from.Text, fromImage, fromPreviewInfo);
        }
        void RefreshToPreview()
        {
            toImage.Source = null;
            toPreview?.Dispose();
            toPreview = LoadDialogPreview(to.Text, toImage, toPreviewInfo);
        }

        void RefreshCount()
        {
            string source = from.Text ?? "";
            int matches = SelectionEditing.CountMaterialMatches(session, source, selectedOnly.IsChecked == true);
            count.Text = $"{matches} matching surface{(matches == 1 ? "" : "s")} in " +
                (selectedOnly.IsChecked == true ? "the current selection" : "the current map") + ".";
            error.Text = "";
            replace.IsEnabled = matches > 0 && !string.IsNullOrEmpty(to.Text) &&
                !string.Equals(source, to.Text, StringComparison.Ordinal);
        }

        from.TextChanged += (_, _) => { RefreshCount(); RefreshFromPreview(); };
        to.TextChanged += (_, _) => { RefreshCount(); RefreshToPreview(); };
        selectedOnly.IsCheckedChanged += (_, _) => RefreshCount();
        chooseFrom.Click += async (_, _) =>
        {
            MaterialPickerOption[] options = session.Document.Brushes.SelectMany(brush => brush.Faces)
                .Select(face => face.Material).Concat(session.Document.Terrains.Select(terrain => terrain.Material))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .GroupBy(name => name, StringComparer.Ordinal)
                .Select(group => new MaterialPickerOption(group.Key, ResolveMaterial(group.Key), group.Count()))
                .ToArray();
            if (await MaterialPickerDialog.ShowAsync(dialog, "Choose material in this map", options, from.Text) is { } name)
                from.Text = name;
        };
        chooseTo.Click += async (_, _) =>
        {
            MaterialPickerOption[] options = _materials.Values
                .Select(material => new MaterialPickerOption(material.Name, material.Material, null)).ToArray();
            if (await MaterialPickerDialog.ShowAsync(dialog, "Choose replacement material", options, to.Text) is { } name)
                to.Text = name;
        };
        cancel.Click += (_, _) => dialog.Close(false);
        replace.Click += (_, _) =>
        {
            try { SelectionEditing.ValidateMaterial(to.Text ?? ""); }
            catch (ArgumentException exception) { error.Text = exception.Message; return; }
            dialog.Close(true);
        };
        RefreshCount();
        RefreshFromPreview();
        RefreshToPreview();
        bool confirmed;
        try { confirmed = await dialogs.ShowModalAsync(() => dialog.ShowDialog<bool>(owner)); }
        finally
        {
            fromImage.Source = toImage.Source = null;
            fromPreview?.Dispose();
            toPreview?.Dispose();
        }
        if (!confirmed) return;
        try
        {
            string source = from.Text ?? "";
            string replacement = to.Text ?? "";
            int changed = SelectionEditing.ReplaceMaterials(session, source, replacement, selectedOnly.IsChecked == true);
            setStatus($"Replaced {changed} material surface{(changed == 1 ? "" : "s")} from ‘{source}’ to ‘{replacement}’.");
        }
        catch (ArgumentException exception) { await dialogs.MessageAsync("Cannot replace materials", exception.Message); }
    }

    private Bitmap? LoadDialogPreview(string? name, Image image, TextBlock info)
    {
        if (string.IsNullOrEmpty(name))
        {
            info.Text = "Choose a material to preview it.";
            return null;
        }
        if (ResolveMaterial(name) is not { } material)
        {
            info.Text = "Preview unavailable. The exact name can still be used.";
            return null;
        }
        try
        {
            Bitmap preview = MaterialImages.Load(material, 96);
            image.Source = preview;
            info.Text = material.IsSky ? "Sky cube · +X face" : material.IsWater ? "Water tint" : "Loaded material preview";
            return preview;
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            info.Text = "Preview unavailable. The exact name can still be used.";
            return null;
        }
    }

    internal void ChooseMaterial(string name)
    {
        if (!_materials.TryGetValue(name, out var material) ||
            !material.Material.PreviewDefinitionAvailable && !material.Material.HasPreviewImage)
            throw new ArgumentException($"Material '{name}' has no available preview.");
        if (ActiveFavoriteCollection() is { } collection &&
            !collection.Materials.Contains(name, StringComparer.Ordinal)) FavoriteCollection.SelectedIndex = 0;
        if (InUseToggle.IsChecked == true && !_usedMaterials.Contains(name)) InUseToggle.IsChecked = false;
        if (AuthoringToolsToggle.IsChecked == true && !material.IsAuthoringTool) AuthoringToolsToggle.IsChecked = false;
        MaterialFilter.Text = name;
        FilterMaterials();
        MaterialList.SelectedItem = material;
        MaterialList.ScrollIntoView(material);
    }

    internal void ReleaseImages(bool invalidateLoad = true)
    {
        if (invalidateLoad) _loadRevision++;
        MaterialList.ItemsSource = null;
        _visibleMaterials.Clear();
        ReleasePreview();
        foreach (var material in _materials.Values) material.Preview?.Dispose();
        _materials.Clear();
        _decodedTiles.Clear();
        _missingMaterials.Clear();
        _availableSkies = null;
        _libraryRoot = null;
        _worldMaterials = null;
        _unsavedMaterialChoices.Clear();
        _materialPage = 0;
        ClearSourceReadiness();
        AuthoringInfo.IsVisible = false;
        AddBuiltInTools();
    }

    private void ReleasePreview()
    {
        MaterialPreview.Source = null;
        _preview?.Dispose();
        _preview = null;
    }

    internal async Task<bool> BrowseAsync(Window owner, EditorSession session, EditorDialogs dialogs,
        Action finishGestures, Action<string> setStatus)
    {
        if (dialogs.BlocksInput) return false;
        finishGestures();
        var folders = await dialogs.ShowModalAsync(() => owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = "Choose CoD4 mod tools, raw assets, or a texture folder", AllowMultiple = false }));
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } root) return false;
        return await LoadFolderAsync(root);
    }

    internal async Task<bool> LoadFolderAsync(string root, bool nonBlocking = false)
    {
        if (_dialogs is not { } dialogs || _session is not { } session || _setStatus is not { } setStatus) return false;
        int revision = ++_loadRevision;
        bool loaded = false;
        bool catalogInstalled = false;
        try
        {
            if (nonBlocking) setStatus("Loading saved material previews…");
            else dialogs.SetBusy(true);
            var (catalog, unsupportedMaterials, assessments) = await Task.Run(() =>
            {
                var (materials, unsupported) = MaterialCatalog.Read(root, includeUnavailable: true);
                var compatibility = materials.Values.ToDictionary(material => material.Name,
                    AssessWorldMaterial, StringComparer.Ordinal);
                return (materials, unsupported, compatibility);
            });
            if (revision != _loadRevision)
                return false;
            ReleaseImages(invalidateLoad: false);
            _libraryRoot = MaterialCatalog.NormalizeRoot(root);
            foreach (MaterialSource source in catalog.Values)
            {
                var assessment = assessments[source.Name];
                _materials[source.Name] = new MaterialThumbnail(source)
                {
                    IsPreferredWorldMaterial = assessment.Preferred,
                    WorldMaterialStatus = assessment.Status,
                    WorldMaterialDetail = assessment.Detail
                };
            }
            _toolMaterialNames = null;
            catalogInstalled = true;
            session.Material = "";
            MaterialName.Text = "None";
            MaterialFilter.Text = "";
            RebuildWorldMaterials();
            loaded = true;
            setStatus($"Loaded {catalog.Count} material definitions from {root}." +
                (unsupportedMaterials > 0 ? $" {unsupportedMaterials} material definitions have no editor preview." : ""));
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            if (revision == _loadRevision)
            {
                if (catalogInstalled) ReleaseImages(invalidateLoad: false);
                if (nonBlocking) setStatus($"Could not load saved materials: {exception.Message}");
                else
                {
                    dialogs.SetBusy(false);
                    await dialogs.MessageAsync("Cannot read materials", exception.Message);
                }
            }
        }
        catch
        {
            if (catalogInstalled && revision == _loadRevision) ReleaseImages(invalidateLoad: false);
            throw;
        }
        finally { if (!nonBlocking) dialogs.SetBusy(false); }
        if (loaded && FolderLoaded is { } loadRelatedAssets) await loadRelatedAssets(root, nonBlocking);
        return loaded;
    }

    private void OnTilePanelSizeChanged(object? sender, SizeChangedEventArgs e) => LoadVisibleThumbnails();

    private void OnTilesViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        _tilesViewport = e.EffectiveViewport;
        LoadVisibleThumbnails();
    }

    // Follow the latest viewport after every decode so a fast scroll or filter discards the old queue.
    private async void LoadVisibleThumbnails()
    {
        if (_loadingTiles) return;
        _loadingTiles = true;
        try
        {
            while (TileRange() is { } range)
            {
                var (first, end, columns) = range;
                int startPrefetch = Math.Max(0, first - columns);
                int endPrefetch = Math.Min(end + columns, _visibleMaterials.Count);
                MaterialThumbnail? tile = NextInRange(first, end) ?? NextInRange(end, endPrefetch)
                    ?? NextInRange(startPrefetch, first);
                if (tile is null) break;
                TrimThumbnailCache(startPrefetch, endPrefetch);
                Bitmap? preview = await Task.Run(() => LoadThumbnail(tile.Material));
                if (_materials.GetValueOrDefault(tile.Name) == tile)
                {
                    tile.CompletePreview(preview);
                    if (preview is not null) _decodedTiles.Enqueue(tile);
                }
                else preview?.Dispose();
            }
        }
        finally { _loadingTiles = false; }
    }

    private void TrimThumbnailCache(int start, int end)
    {
        const int capacity = 256;
        if (_decodedTiles.Count < capacity || _decodedTiles.Count <= 2 * (end - start)) return;
        var keep = new HashSet<MaterialThumbnail>();
        for (int i = start; i < end; i++) keep.Add(_visibleMaterials[i]);
        int count = _decodedTiles.Count;
        for (int i = 0; i < count && _decodedTiles.Count > capacity / 2; i++)
        {
            var oldest = _decodedTiles.Dequeue();
            if (keep.Contains(oldest)) _decodedTiles.Enqueue(oldest);
            else oldest.ReleasePreview();
        }
    }

    private static Bitmap? LoadThumbnail(MaterialSource source)
    {
        try { return MaterialImages.Load(source, 96); }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception)) { return null; }
    }

    private (int First, int End, int Columns)? TileRange()
    {
        if (VisualRoot is null || !IsEffectivelyVisible || _visibleMaterials.Count == 0 || _tilesViewport.Height <= 0 ||
            MaterialList.ItemsPanelRoot is not WrapPanel panel || panel.Bounds.Width <= 0 ||
            MaterialList.ContainerFromIndex(0) is not Control first || first.Bounds.Height <= 0) return null;

        double tileWidth = first.Bounds.Width + first.Margin.Left + first.Margin.Right;
        double tileHeight = first.Bounds.Height + first.Margin.Top + first.Margin.Bottom;
        int columns = Math.Max(1, (int)Math.Floor(panel.Bounds.Width / tileWidth));
        double top = Math.Clamp(_tilesViewport.Y, 0, panel.Bounds.Height);
        double bottom = Math.Clamp(_tilesViewport.Bottom, top, panel.Bounds.Height);
        int firstVisible = Math.Min((int)Math.Floor(top / tileHeight) * columns, _visibleMaterials.Count);
        int end = Math.Min((int)Math.Ceiling(bottom / tileHeight) * columns, _visibleMaterials.Count);
        return (firstVisible, end, columns);
    }

    private MaterialThumbnail? NextInRange(int start, int limit)
    {
        for (int i = start; i < limit; i++)
            if (_visibleMaterials[i].NeedsPreview) return _visibleMaterials[i];
        return null;
    }

    private bool RefreshUsedMaterials(EditorSession session)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var authored = new HashSet<string>(StringComparer.Ordinal);
        Add(session.Document);
        foreach (var instance in session.Document.Entities.Where(PrefabLibrary.IsPrefab))
            if (session.Prefabs.GetPreview(instance, session.FilePath) is { } preview) Add(preview);
        if (_usedMaterials.SetEquals(used) && _authoredUsedMaterials.SetEquals(authored)) return false;
        _usedMaterials = used;
        _authoredUsedMaterials = authored;
        return true;

        void Add(MapDocument document)
        {
            foreach (string name in document.Brushes.SelectMany(brush => brush.Faces).Select(face => face.Material)
                         .Concat(document.Terrains.Select(terrain => terrain.Material)))
            {
                authored.Add(name);
                if (_worldMaterials is { } lookup && lookup.Materials.TryGetValue(name, out MaterialSource? source) &&
                    source.CatalogIssue is null)
                    used.Add(source.Name);
                else
                    used.Add(name);
            }
        }
    }

    private string[] AmbiguousUsedNames() => _worldMaterials is not { } lookup ? [] :
        _authoredUsedMaterials.Where(name => lookup.Candidates(name).Count > 1)
            .Order(StringComparer.Ordinal).ToArray();

    private async Task PromptForMaterialVariantAsync(string authoredName, EditorDialogs dialogs)
    {
        if (_worldMaterials is not { } lookup || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        IReadOnlyList<string> candidates = lookup.Candidates(authoredName);
        if (candidates.Count < 2) return;
        var options = candidates.Select(name => new MaterialPickerOption(name,
            _materials.GetValueOrDefault(name)?.Material, null)).ToArray();
        string? initial = lookup.Materials.TryGetValue(authoredName, out MaterialSource? current) &&
            current.CatalogIssue is null ? current.Name : null;
        string? chosen = await dialogs.ShowModalAsync(() => MaterialPickerDialog.ShowAsync(owner,
            $"Choose source for {authoredName}", options, initial));
        if (chosen is null || _settings is not { } settings || _libraryRoot is not { } root) return;
        if (_mapPath is { } mapPath)
        {
            SaveMaterialChoice(settings, mapPath, root, authoredName, chosen);
            settings.Save();
        }
        else _unsavedMaterialChoices[authoredName] = chosen;
        RebuildWorldMaterials();
        _setStatus?.Invoke($"{authoredName} resolves to {chosen} in this map and library.");
    }

    private static (bool Preferred, string Status, string Detail) AssessWorldMaterial(MaterialSource material)
    {
        string name = material.Name;
        if (ClipBrushMaterial.IsCollisionOnly(name) || CaulkMaterial.IsCaulk(name))
            return (false, "IW4 built-in world brush tool", "The compiler handles this exact IW4 tool name on world brushes. Follow its brush usage guidance.");
        if (SpatialBrushMaterial.IsSpatial(name))
            return (false, "IW4 special brush tool", "The compiler accepts this exact tool name only in a valid portal or light-grid world brush.");
        if (name == MapCompiler.TriggerMaterial)
            return (false, "IW4 trigger brush tool", "The compiler accepts trigger only on every face of a trigger_* entity brush, not a world brush.");
        if (name == MapCompiler.VolumeMaterial)
            return (false, "IW4 volume brush tool", "The compiler accepts volume only on every face of a non-glass info_volume entity brush, not a world brush.");
        if (material.CatalogIssue is { } catalogIssue)
            return (false, "Material definition unavailable", catalogIssue);
        if (material.Cod4SourcePath is not null)
        {
            var game = material.GameMaterial ?? material;
            return game.TechniqueSet == Cod4MaterialConversion.SourceTechnique
                ? (false, "CoD4 SDK material", "Build checks this opaque world material and converts its textures for PS3.")
                : (false, "Preview only", $"PS3 conversion does not support CoD4 technique '{game.TechniqueSet}'.");
        }
        if (material.SourceDirectory is null)
            return (false, "Preview only · IW4 source needed", MaterialSource.IsStockTool(name)
                ? "This stock tool name has no built-in compiler rule. Supply an IW4 material source if it should render in a built map."
                : "The loaded image has no IW4 material source. It can be previewed and assigned, but cannot build as a world surface.");
        string? issue = MapCompiler.GetWaterMaterialProfileIssue(material) ??
            MapCompiler.GetWorldMaterialProfileIssue(material, staticMaterial: true);
        if (issue is not null)
            return (false, "Outside IW4 world profile", issue);
        if (!material.IsWater && !File.Exists(material.ImagePath))
            return (false, "IW4 material image unavailable", "The compiler requires an available material image for this world surface.");
        return (true, "IW4 world profile · source check on selection",
            "The parsed IW4 material matches the compiler's world surface profile. Select it to check its source dependencies.");
    }

    private void FilterMaterials(bool preservePage = false)
    {
        if (!preservePage) _materialPage = 0;
        string filter = MaterialFilter.Text ?? "";
        bool inUse = InUseToggle.IsChecked == true;
        ResolveVariantsButton.IsVisible = inUse && AmbiguousUsedNames().Length > 0;
        bool authoringTools = AuthoringToolsToggle.IsChecked == true;
        MaterialFavoriteCollection? collection = ActiveFavoriteCollection();
        HashSet<string>? favorites = collection is null ? null : new(collection.Materials, StringComparer.Ordinal);
        // Keep referenced but absent definitions discoverable without adding them to the renderer's catalog.
        var candidates = _materials.Values.Where(IsResolvedDefinition);
        if (inUse)
        {
            foreach (string name in _usedMaterials.Where(name => !_materials.TryGetValue(name, out var item) ||
                                                                 !IsResolvedDefinition(item)))
            {
                MaterialSource source = _worldMaterials is { } lookup && lookup.Materials.TryGetValue(name, out MaterialSource? unresolved)
                    ? unresolved : new MaterialSource(name, "", false,
                        IW4.Game.Assets.Material.MaterialSamplerState.None) { PreviewDefinitionAvailable = false };
                _missingMaterials.TryAdd(name, new MaterialThumbnail(source)
                {
                    WorldMaterialStatus = source.CatalogIssue is null ? "Material definition unavailable" : "Choose material source",
                    WorldMaterialDetail = source.CatalogIssue ?? "No material definition was found for this authored name."
                });
            }
            candidates = candidates.Concat(_missingMaterials.Values.Where(material => _usedMaterials.Contains(material.Name)));
        }
        int available = _materials.Count;
        MaterialThumbnail[] matches = candidates.Where(material =>
                (favorites is null || favorites.Contains(material.Name)) &&
                (!inUse || _usedMaterials.Contains(material.Name)) &&
                (!authoringTools || material.IsAuthoringTool) &&
                material.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(material => material.Name.Equals(filter, StringComparison.OrdinalIgnoreCase))
            .ThenBy(material => material.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        int pageCount = Math.Max(1, (matches.Length + MaterialPageSize - 1) / MaterialPageSize);
        _materialPage = Math.Clamp(_materialPage, 0, pageCount - 1);
        int first = _materialPage * MaterialPageSize;
        var shown = matches.Skip(first).Take(MaterialPageSize).ToArray();
        bool paged = matches.Length > MaterialPageSize;
        MaterialPager.IsVisible = paged;
        PreviousMaterialsButton.IsEnabled = _materialPage > 0;
        NextMaterialsButton.IsEnabled = _materialPage + 1 < pageCount;
        MaterialPageInfo.Text = paged ? $"{_materialPage + 1:N0} / {pageCount:N0}" : "";
        ToolTip.SetTip(MaterialPageInfo, paged
            ? $"Materials {first + 1:N0}–{first + shown.Length:N0} of {matches.Length:N0}"
            : null);
        EmptyState.IsVisible = shown.Length == 0;
        EmptyState.Text = available == 0 ? "Choose an asset library to browse materials." :
            "No materials match the current filters.";
        var selected = MaterialList.SelectedItem as MaterialThumbnail;
        _filtering = true;
        try
        {
            if (!ReferenceEquals(MaterialList.ItemsSource, _visibleMaterials)) MaterialList.ItemsSource = _visibleMaterials;
            // Keep unchanged tiles and send at most two collection notifications when a page or ranking changes.
            int shared = Math.Min(_visibleMaterials.Count, shown.Length);
            int prefix = 0;
            while (prefix < shared && ReferenceEquals(_visibleMaterials[prefix], shown[prefix])) prefix++;
            int suffix = 0;
            while (suffix < shared - prefix && ReferenceEquals(_visibleMaterials[^(suffix + 1)], shown[^(suffix + 1)])) suffix++;
            int removed = _visibleMaterials.Count - prefix - suffix;
            if (removed > 0) _visibleMaterials.RemoveRange(prefix, removed);
            int added = shown.Length - prefix - suffix;
            if (added > 0) _visibleMaterials.InsertRange(prefix, new ArraySegment<MaterialThumbnail>(shown, prefix, added));
            MaterialList.SelectedItem = selected is not null && shown.Contains(selected) ? selected : null;
        }
        finally { _filtering = false; }
        if (preservePage && shown.Length > 0) MaterialList.ScrollIntoView(0);
        LoadVisibleThumbnails();
        if (selected is not null && MaterialList.SelectedItem is null)
        {
            ReleasePreview();
            ClearSourceReadiness();
            PreviewInfo.Text = "Choose a material to preview.";
            AuthoringInfo.IsVisible = false;
        }
        string count = inUse || matches.Length == available
            ? $"{matches.Length:N0} {(matches.Length == 1 ? "material" : "materials")}"
            : $"{matches.Length:N0} of {available:N0} materials";
        MaterialInfo.Text = count + (inUse ? " · in use" : "") +
            (collection is null ? "" : $" · {collection.Name}") +
            (authoringTools ? " · tool materials" : "");
    }
    internal bool UseMaterial(EditorSession session, MaterialSource material)
    {
        MaterialList.SelectedItem = null;
        PreviewMaterial(session, material);
        return session.Material == material.Name;
    }

    private void PreviewMaterial(EditorSession session) =>
        PreviewMaterial(session, (MaterialList.SelectedItem as MaterialThumbnail)?.Material);

    private void PreviewMaterial(EditorSession session, MaterialSource? material)
    {
        ReleasePreview();
        PreviewInfo.Text = "Choose a material to preview.";
        AuthoringInfo.IsVisible = false;
        ToolTip.SetTip(PreviewInfo, null);
        _ = RefreshSourceReadinessAsync();
        if (material is null) return;
        var thumbnail = _materials.GetValueOrDefault(material.Name) ?? new MaterialThumbnail(material);
        AuthoringInfo.IsVisible = thumbnail.IsAuthoringTool;
        AuthoringInfo.Text = thumbnail.IsAuthoringTool ? thumbnail.AuthoringTip : "";
        if (material.CatalogIssue is { } issue)
        {
            PreviewInfo.Text = issue;
            ToolTip.SetTip(PreviewInfo, issue);
            return;
        }
        session.Material = "";
        if (material.IsBuiltInTool && !material.HasPreviewImage)
        {
            PreviewInfo.Text = "Built-in IW4 authoring surface · no image needed.";
            session.Material = material.Name;
            session.Refresh();
            return;
        }
        try
        {
            _preview = MaterialImages.Load(material, 256);
            MaterialPreview.Source = _preview;
            PreviewInfo.Text = material.UsesBuiltInToolArtwork ? "Editor tool artwork · source readiness varies" :
                material.UsesBuiltInWhiteImage ? MaterialSource.BuiltInWhiteImage : material.IsWater
                ? "Water · appearance and motion are editable in the inspector."
                : Path.GetFileName(material.ImagePath) + (material.IsSky ? " · Sky cube, +X face" : "");
            session.Material = material.Name;
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            PreviewInfo.Text = "Preview unavailable";
            ToolTip.SetTip(PreviewInfo, exception.Message);
        }
        session.Refresh();
    }
    private async Task ApplyMaterialAsync(EditorSession session, EditorDialogs dialogs, Action finishGestures,
        MaterialThumbnail material)
    {
        if (dialogs.BlocksInput) return;
        if (_worldMaterials is { } lookup && lookup.Materials.TryGetValue(material.Name, out MaterialSource? unresolved) &&
            unresolved.CatalogIssue is not null)
        {
            if (lookup.Candidates(material.Name).Count > 1)
                await PromptForMaterialVariantAsync(material.Name, dialogs);
            else _setStatus?.Invoke(unresolved.CatalogIssue);
            return;
        }
        if (!material.Material.PreviewDefinitionAvailable && !material.Material.HasPreviewImage) return;
        finishGestures();
        try
        {
            string name = material.Name;
            if (!material.Material.IsWater && !material.Material.HasPreviewImage)
                throw new ArgumentException("Choose a material with an available image or recognized native water profile from the browser.");
            // Selection already decoded the full preview, even if the tile is still queued.
            if ((_preview is null || session.Material != name) && (!material.Material.IsBuiltInTool || material.Material.HasPreviewImage))
            {
                using var image = MaterialImages.Load(material.Material, 256);
            }
            if (session.Tool == EditorTool.Brush)
            {
                session.Material = name;
                session.Refresh();
                _setStatus?.Invoke($"Draw the next brush with {name}.");
                return;
            }
            bool hasSurfaceSelection = SurfaceEditing.GetFaces(session).Any() ||
                session.Selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>().Any() ||
                session.Selection.Items.OfType<MapEntity>().Any(entity => entity.Terrains.Count > 0);
            if (material.IsSky && hasSurfaceSelection) SkyEditing.Apply(session, material.Material);
            else SelectionEditing.ApplyMaterial(session, name);
        }
        catch (ArgumentException exception) { await dialogs.MessageAsync("Material name", exception.Message); }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception)) { await dialogs.MessageAsync("Cannot read material image", exception.Message); }
    }

}
