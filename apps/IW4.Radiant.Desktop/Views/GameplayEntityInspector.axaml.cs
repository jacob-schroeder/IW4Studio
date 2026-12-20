using Avalonia.Controls;
using System.Globalization;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Views;

public partial class GameplayEntityInspector : UserControl
{
    private MapEntity? _shownEntity;
    private EditorSession? _session;

    public GameplayEntityInspector() => InitializeComponent();
    internal event Action<string>? PlacementRequested;
    internal event Action? ModelBrowserRequested;
    internal event Action? PrefabBrowserRequested;

    internal void InitializeActions(EditorSession session, EditorDialogs dialogs, Action finishGestures)
    {
        _session = session;
        NavigationLinkType.ItemsSource = NavigationEditing.LinkTypes;
        NavigationLinkType.SelectedItem = "walk";
        NavigationLinkType.SelectionChanged += (_, _) =>
        {
            NavigationOneWay.IsChecked = NavigationLinkType.SelectedItem is "jump" or "drop" or "mantle" or "ladder";
            NavigationOneWay.IsEnabled = NavigationLinkType.SelectedItem is not ("drop" or "ladder" or "blocked");
        };
        Category.ItemsSource = GameplayEntityEditing.Types.Select(type => type.Category).Distinct().Prepend("All types").ToArray();
        Category.SelectedIndex = 0;
        EntityFilter.TextChanged += (_, _) => FilterTypes();
        Category.SelectionChanged += (_, _) => FilterTypes();
        EntityTypes.SelectionChanged += (_, _) =>
        {
            if (EntityTypes.SelectedItem is not GameplayEntityType type) return;
            TypeDescription.Text = type.Description;
            CreateButton.Content = type.Creation switch
            {
                GameplayEntityCreation.Brush => "Create from selected brushes",
                GameplayEntityCreation.ConvertModels => "Convert selected models",
                GameplayEntityCreation.ModelBrowser => "Choose model…",
                GameplayEntityCreation.PrefabBrowser => "Choose prefab…",
                GameplayEntityCreation.Group => "Group selection",
                _ => "Place entity"
            };
            CreateButton.IsEnabled = GameplayEntityEditing.CanCreate(session, type);
        };
        FilterTypes();
        CreateButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || EntityTypes.SelectedItem is not GameplayEntityType type) return;
            finishGestures();
            await ActAsync(() =>
            {
                if (type.Creation == GameplayEntityCreation.Brush) GameplayEntityEditing.CreateBrushEntity(session, type.Name);
                else if (type.Creation == GameplayEntityCreation.ConvertModels) GameplayEntityEditing.ConvertModels(session);
                else if (type.Creation == GameplayEntityCreation.ModelBrowser) ModelBrowserRequested?.Invoke();
                else if (type.Creation == GameplayEntityCreation.PrefabBrowser) PrefabBrowserRequested?.Invoke();
                else if (type.Creation == GameplayEntityCreation.Group) GameplayEntityEditing.Group(session);
                else PlacementRequested?.Invoke(type.Name);
            });
        };
        ApplyButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity) return;
            finishGestures();
            await ActAsync(() => GameplayEntityEditing.ApplyFields(session, entity,
                TargetName.Text ?? "", Target.Text ?? "", Angles.Text ?? "", SpawnFlags.Text ?? "",
                Radius.Text ?? "", HeightValue.Text ?? "", Damage.Text ?? ""));
        };
        ConnectButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            finishGestures(); await ActAsync(() => GameplayEntityEditing.Connect(session));
        };
        DisconnectButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput) return;
            finishGestures(); await ActAsync(() => GameplayEntityEditing.Disconnect(session));
        };
        ApplyNavigationButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity) return;
            finishGestures();
            await ActAsync(() => NavigationEditing.SetNode(session, entity,
                NavigationId.Text ?? "", NavigationLayer.Text ?? "ground"));
        };
        AddNavigationLinkButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity ||
                NavigationTarget.SelectedItem is not string target) return;
            finishGestures();
            await ActAsync(() => NavigationEditing.AddLink(session, entity, target,
                NavigationLinkType.SelectedItem as string ?? "walk", NavigationOneWay.IsChecked == true));
        };
        RemoveNavigationLinkButton.Click += async (_, _) =>
        {
            if (dialogs.BlocksInput || session.Selection.Active is not MapEntity entity ||
                NavigationLinks.SelectedItem is not NavigationEditing.Link link) return;
            finishGestures();
            await ActAsync(() => NavigationEditing.RemoveLink(session, entity, link));
        };

        async Task ActAsync(Action action)
        {
            try { action(); RefreshSelection(session); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                { await dialogs.MessageAsync("Gameplay entity", exception.Message); }
        }
    }

    internal void RefreshSelection(EditorSession session)
    {
        MapEntity? entity = session.Selection.Active as MapEntity;
        GameplayFields.IsVisible = entity is not null && entity.ClassName is not ("stage" or "worldspawn");
        if (entity?.ClassName == "worldspawn") entity = null;
        Fields.IsEnabled = ApplyButton.IsEnabled = entity is not null;
        RadiusFields.IsVisible = entity?.ClassName == "trigger_radius";
        DamageFields.IsVisible = entity?.ClassName == "trigger_hurt";
        bool fieldFocused = new[] { TargetName, Target, Angles, SpawnFlags, Radius, HeightValue, Damage }.Any(box => box.IsKeyboardFocusWithin);
        if (!ReferenceEquals(_shownEntity, entity) || !fieldFocused)
        {
            TargetName.Text = entity?.Properties.GetValueOrDefault("targetname", "") ?? "";
            Target.Text = entity?.Properties.GetValueOrDefault("target", "") ?? "";
            SpawnFlags.Text = entity?.Properties.GetValueOrDefault("spawnflags", "") ?? "";
            Radius.Text = entity?.Properties.GetValueOrDefault("radius", "") ?? "";
            HeightValue.Text = entity?.Properties.GetValueOrDefault("height", "") ?? "";
            Damage.Text = entity?.Properties.GetValueOrDefault("dmg", "") ?? "";
            try
            {
                var angles = entity is null ? System.Numerics.Vector3.Zero : EntityOrientation.Read(entity);
                Angles.Text = FormattableString.Invariant($"{angles.X:G9} {angles.Y:G9} {angles.Z:G9}");
            }
            catch (ArgumentException) { Angles.Text = entity?.Properties.GetValueOrDefault("angles", "") ?? ""; }
        }
        RefreshNavigation(session, entity);
        _shownEntity = entity;
        RefreshVehiclePath(session, entity);
        FieldInfo.Text = entity is null ? "Select an entity to edit its gameplay fields." :
            GameplayEntityEditing.Types.FirstOrDefault(type => type.Name == entity.ClassName)?.Description ?? $"{entity.ClassName} - Native target and orientation fields.";
        if (entity?.ClassName == "trigger_radius" && !GameplayEntityEditing.TryRadiusDimensions(entity, out _, out _))
            FieldInfo.Text = "Radius and height must be positive finite numbers before the trigger volume can be displayed.";
        int selectedEntities = session.Selection.Items.OfType<MapEntity>().Count(candidate => candidate.ClassName != "worldspawn");
        ConnectButton.IsEnabled = selectedEntities >= 2 && selectedEntities == session.Selection.Count;
        DisconnectButton.IsEnabled = session.Selection.Items.OfType<MapEntity>().Any(candidate => candidate.Properties.ContainsKey("target"));
        if (EntityTypes.SelectedItem is GameplayEntityType selectedType)
            CreateButton.IsEnabled = GameplayEntityEditing.CanCreate(session, selectedType);
        string name = entity?.Properties.GetValueOrDefault("targetname", "") ?? "";
        string target = entity?.Properties.GetValueOrDefault("target", "") ?? "";
        int incoming = name.Length > 0 ? session.Document.Entities.Count(candidate => candidate.Properties.GetValueOrDefault("target") == name) : 0;
        int destinations = target.Length > 0 ? session.Document.Entities.Count(candidate => candidate.Properties.GetValueOrDefault("targetname") == target) : 0;
        LinkInfo.Text = entity is null ? "Select sources, then add the destination last to connect." :
            $"{incoming} incoming links" + (target.Length == 0 ? " - no outgoing target" : $" - target {target}: {destinations} matches") +
            (target.Length > 0 && destinations == 0 ? " (unresolved in this map)" : "");
    }

    private void RefreshNavigation(EditorSession session, MapEntity? entity)
    {
        bool isNode = entity is not null && NavigationEditing.IsNode(entity);
        NavigationPanel.IsVisible = isNode;
        if (!isNode || entity is null) return;
        if (!ReferenceEquals(_shownEntity, entity) || !NavigationId.IsKeyboardFocusWithin)
            NavigationId.Text = entity.Properties["nav_id"];
        if (!ReferenceEquals(_shownEntity, entity) || !NavigationLayer.IsKeyboardFocusWithin)
            NavigationLayer.Text = entity.Properties.GetValueOrDefault("nav_layer", "ground");
        string? selectedTarget = NavigationTarget.SelectedItem as string;
        string ownId = entity.Properties["nav_id"];
        string[] targets = session.Document.Entities.Where(NavigationEditing.IsNode)
            .Select(node => node.Properties["nav_id"]).Where(id => id != ownId).ToArray();
        NavigationTarget.ItemsSource = targets;
        NavigationTarget.SelectedItem = selectedTarget is not null && targets.Contains(selectedTarget) ? selectedTarget : null;
        var selectedLink = NavigationLinks.SelectedItem as NavigationEditing.Link;
        try
        {
            NavigationLinks.ItemsSource = NavigationEditing.ReadLinks(entity);
            NavigationLinks.SelectedItem = selectedLink;
            NavigationIssue.IsVisible = false;
        }
        catch (ArgumentException exception)
        {
            NavigationLinks.ItemsSource = Array.Empty<NavigationEditing.Link>();
            NavigationIssue.Text = exception.Message;
            NavigationIssue.IsVisible = true;
        }
    }

    private void RefreshVehiclePath(EditorSession session, MapEntity? entity)
    {
        VehiclePathPanel.IsVisible = entity is not null && VehiclePathPreview.IsNode(entity);
        if (!VehiclePathPanel.IsVisible || entity is null) return;
        var preview = new VehiclePathPreview(session.Document);
        if (preview.Find(entity) is not { } selected) return;
        HashSet<VehiclePathPreview.Node> connected = preview.ConnectedTo(selected);
        int cycles = connected.Count(node => node.Cycle);
        int issues = connected.Count(node => node.Warnings.Count > 0);
        string destination = selected.Target.Length == 0 ? "route end" :
            selected.Next is null ? $"unresolved target {selected.Target}" : $"next: {selected.Next.Name}";
        VehiclePathSummary.Text = $"{DisplayName(selected.Name)} → {destination}\n" +
            $"{connected.Count} connected nodes - {issues} with issues - {cycles} in cycles";

        string heading = selected.AuthoredHeading is not null ? "authored" :
            selected.Heading is not null ? "follows path" : "not available";
        string speed = selected.SpeedMph is { } mph ? mph.ToString("G4", CultureInfo.InvariantCulture) + " mph" : "inherited / unset";
        string lookahead = selected.LookaheadSeconds is { } seconds ? seconds.ToString("G4", CultureInfo.InvariantCulture) + " s" : "inherited / unset";
        VehiclePathMetrics.Text = $"Heading: {heading} - Speed: {speed} - Lookahead: {lookahead}" +
            (preview.LookaheadSegments(selected).Count > 0 ? "\nDashed route shows authored speed × lookahead." : "");

        string[] warnings = preview.Nodes.Where(connected.Contains)
            .SelectMany(node => node.Warnings.Select(warning => $"{DisplayName(node.Name)}: {warning}")
                .Concat(node.Cycle ? new[] { $"{DisplayName(node.Name)}: path cycle" } : Array.Empty<string>()))
            .Take(4).ToArray();
        VehiclePathIssues.IsVisible = warnings.Length > 0;
        VehiclePathIssues.Text = string.Join('\n', warnings);
    }

    private static string DisplayName(string name) => name.Length == 0 ? "Unnamed node" : name;

    private void FilterTypes()
    {
        string filter = EntityFilter.Text ?? "", category = Category.SelectedItem as string ?? "All types";
        var types = GameplayEntityEditing.Types.Where(type => (category == "All types" || type.Category == category) &&
            (type.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || type.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray();
        EntityTypes.ItemsSource = types;
        EntityTypes.SelectedIndex = types.Length > 0 ? 0 : -1;
        CreateButton.IsEnabled = types.Length > 0 && _session is { } session && GameplayEntityEditing.CanCreate(session, types[0]);
        if (types.Length == 0) TypeDescription.Text = "No matching native entity types.";
    }
}
