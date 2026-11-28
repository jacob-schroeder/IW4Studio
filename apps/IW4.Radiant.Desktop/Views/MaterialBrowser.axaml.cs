using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Views;

public partial class MaterialBrowser : UserControl
{
    private readonly Dictionary<string, MaterialThumbnail> _materials = new(StringComparer.Ordinal);
    private readonly AvaloniaList<MaterialThumbnail> _visibleMaterials = [];
    private HashSet<string> _usedMaterials = new(StringComparer.Ordinal);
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
    private readonly Dictionary<string, MaterialThumbnail> _missingMaterials = new(StringComparer.Ordinal);
    private string[]? _toolMaterialNames;

    public MaterialBrowser()
    {
        InitializeComponent();
        AddBuiltInTools();
    }

    private void AddBuiltInTools()
    {
        _toolMaterialNames = null;
        foreach (string name in MaterialSource.StockToolNames)
            _materials.TryAdd(name, new MaterialThumbnail(new MaterialSource(name, "", false,
                IW4.Game.Assets.Material.MaterialSamplerState.None) { PreviewDefinitionAvailable = false }));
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
        AuthoringToolsToggle.IsCheckedChanged += (_, _) => FilterMaterials();
        InUseToggle.IsCheckedChanged += (_, _) =>
        {
            if (InUseToggle.IsChecked == true) RefreshUsedMaterials(session);
            FilterMaterials();
        };
        session.Changed += (_, _) =>
        {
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
    internal MaterialPickerOption[] AvailableMaterialOptions =>
        _materials.Values.Where(item => item.Material.IsBuiltInTool || item.Material.UsesBuiltInToolArtwork ||
                _libraryRoot is { } root && Directory.Exists(Path.Combine(root, "materials")) &&
                item.Material.PreviewDefinitionAvailable)
            .Select(item => new MaterialPickerOption(item.Name, item.Material, null)).ToArray();
    internal MaterialSource? ResolveMaterial(string name) =>
        _materials.GetValueOrDefault(name) is { Material: { PreviewDefinitionAvailable: true } or
            { IsEditorOnly: true } or { IsBuiltInTool: true } or { UsesBuiltInToolArtwork: true } } thumbnail
            ? thumbnail.Material : null;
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
        FavoriteCollection.SelectionChanged += (_, _) =>
        {
            if (!_updatingCollections) FilterMaterials();
        };
        RefreshCollectionChoices(null);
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
                new Border { Width = 72, Height = 72, Background = new SolidColorBrush(Color.Parse("#303237")),
                    BorderBrush = new SolidColorBrush(Color.Parse("#45484E")), BorderThickness = new Thickness(1),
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
            var (catalog, unsupportedMaterials) = await Task.Run(() => MaterialCatalog.Read(root, includeUnavailable: true));
            if (revision != _loadRevision)
                return false;
            ReleaseImages(invalidateLoad: false);
            _libraryRoot = MaterialCatalog.NormalizeRoot(root);
            foreach (MaterialSource source in catalog.Values)
                _materials[source.Name] = new MaterialThumbnail(source);
            _toolMaterialNames = null;
            catalogInstalled = true;
            session.Material = "";
            MaterialName.Text = "";
            MaterialFilter.Text = "";
            FilterMaterials();
            CatalogChanged?.Invoke();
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
        Add(session.Document);
        foreach (var instance in session.Document.Entities.Where(PrefabLibrary.IsPrefab))
            if (session.Prefabs.GetPreview(instance, session.FilePath) is { } preview) Add(preview);
        if (_usedMaterials.SetEquals(used)) return false;
        _usedMaterials = used;
        return true;

        void Add(MapDocument document)
        {
            used.UnionWith(document.Brushes.SelectMany(brush => brush.Faces).Select(face => face.Material));
            used.UnionWith(document.Terrains.Select(terrain => terrain.Material));
        }
    }

    private void FilterMaterials()
    {
        string filter = MaterialFilter.Text ?? "";
        bool inUse = InUseToggle.IsChecked == true;
        bool authoringTools = AuthoringToolsToggle.IsChecked == true;
        MaterialFavoriteCollection? collection = ActiveFavoriteCollection();
        HashSet<string>? favorites = collection is null ? null : new(collection.Materials, StringComparer.Ordinal);
        // Keep referenced but absent definitions discoverable without adding them to the renderer's catalog.
        var candidates = _materials.Values.AsEnumerable();
        if (inUse)
        {
            foreach (string name in _usedMaterials.Where(name => !_materials.ContainsKey(name)))
                _missingMaterials.TryAdd(name, new MaterialThumbnail(new MaterialSource(name, "", false,
                    IW4.Game.Assets.Material.MaterialSamplerState.None) { PreviewDefinitionAvailable = false }));
            candidates = candidates.Concat(_missingMaterials.Values.Where(material =>
                _usedMaterials.Contains(material.Name) && !_materials.ContainsKey(material.Name)));
        }
        int available = _materials.Count;
        MaterialThumbnail[] matches = candidates.Where(material =>
                (favorites is null || favorites.Contains(material.Name)) &&
                (!inUse || _usedMaterials.Contains(material.Name)) &&
                (!authoringTools || material.IsAuthoringTool) &&
                material.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(material => material.Name.Equals(filter, StringComparison.OrdinalIgnoreCase))
            .ThenBy(material => material.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var shown = matches.Take(2000).ToArray();
        EmptyState.IsVisible = shown.Length == 0;
        EmptyState.Text = available == 0 ? "Choose an asset library to browse materials." :
            "No materials match the current filters.";
        var selected = MaterialList.SelectedItem as MaterialThumbnail;
        _filtering = true;
        try
        {
            if (!ReferenceEquals(MaterialList.ItemsSource, _visibleMaterials)) MaterialList.ItemsSource = _visibleMaterials;
            for (int index = 0; index < shown.Length; index++)
            {
                if (index < _visibleMaterials.Count && ReferenceEquals(_visibleMaterials[index], shown[index])) continue;
                int currentIndex = _visibleMaterials.IndexOf(shown[index]);
                if (currentIndex >= index) _visibleMaterials.RemoveAt(currentIndex);
                _visibleMaterials.Insert(index, shown[index]);
            }
            while (_visibleMaterials.Count > shown.Length) _visibleMaterials.RemoveAt(_visibleMaterials.Count - 1);
            MaterialList.SelectedItem = selected is not null && shown.Contains(selected) ? selected : null;
        }
        finally { _filtering = false; }
        LoadVisibleThumbnails();
        if (selected is not null && MaterialList.SelectedItem is null)
        {
            ReleasePreview();
            ClearSourceReadiness();
            PreviewInfo.Text = "Choose a material to preview.";
            AuthoringInfo.IsVisible = false;
        }
        MaterialInfo.Text = (inUse ? $"{matches.Length} materials" : matches.Length == available
            ? $"{available} materials"
            : $"{matches.Length} of {available} materials") + (inUse ? " · in use" : "") +
            (collection is null ? "" : $" · {collection.Name}") +
            (authoringTools ? " · tool materials" : "") +
            (matches.Length > 2000 ? " · first 2,000 shown; narrow search" : "");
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
        MaterialName.Text = material.Name;
        var thumbnail = _materials.GetValueOrDefault(material.Name) ?? new MaterialThumbnail(material);
        AuthoringInfo.IsVisible = thumbnail.IsAuthoringTool;
        AuthoringInfo.Text = thumbnail.IsAuthoringTool ? thumbnail.AuthoringTip : "";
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
        if (dialogs.BlocksInput || !material.Material.PreviewDefinitionAvailable && !material.Material.HasPreviewImage) return;
        finishGestures();
        try
        {
            string name = material.Name;
            if (!material.Material.IsWater && !material.Material.HasPreviewImage)
                throw new ArgumentException("Choose a material with an available image or recognized native water profile from the browser.");
            bool hasSurfaceSelection = SurfaceEditing.GetFaces(session).Any() ||
                session.Selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>().Any() ||
                session.Selection.Items.OfType<MapEntity>().Any(entity => entity.Terrains.Count > 0);
            // Selection already decoded the full preview, even if the tile is still queued.
            if ((_preview is null || session.Material != name) && (!material.Material.IsBuiltInTool || material.Material.HasPreviewImage))
            {
                using var image = MaterialImages.Load(material.Material, 256);
            }
            if (material.IsSky && hasSurfaceSelection) SkyEditing.Apply(session, material.Material);
            else SelectionEditing.ApplyMaterial(session, name);
        }
        catch (ArgumentException exception) { await dialogs.MessageAsync("Material name", exception.Message); }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception)) { await dialogs.MessageAsync("Cannot read material image", exception.Message); }
    }

}
