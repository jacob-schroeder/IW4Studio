using IW4.Game.Assets.Menu;
using IW4.Game.Zone;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Rendering;
using IW4.Studio.Documents;
using IW4.Studio.Documents.MenuEditing;

namespace IW4.Studio.Desktop.ViewModels.Menu;

/// <summary>
/// Desktop host for one ordered MenuFile registration list. The selected
/// logical Menu is resolved through the same document authority as a
/// top-level Menu tab, regardless of whether this registration is inline or
/// packed.
/// </summary>
internal sealed class MenuFileEditorViewModel : MenuEditorHostViewModel
{
    private MenuFileEditorSnapshot? _snapshot;
    private IReadOnlyList<MenuFileRegistrationViewModel> _registrations = [];
    private MenuFileRegistrationViewModel? _selectedRegistration;
    private bool _canRevertWithoutSplittingAuthority;
    private bool _isReplacingRegistrations;

    public MenuFileEditorViewModel(
        AssetEditorSession session,
        MenuEditingCoordinator coordinator,
        IMenuPreviewMaterialResolver materialResolver,
        IMenuTextResourceResolver textResourceResolver,
        Func<XAssetType, string?, bool>? isAssetReferenceResolved = null)
        : base(XAssetType.MenuFile, session, coordinator, materialResolver, textResourceResolver, isAssetReferenceResolved)
    {
        RemoveRegistrationCommand = new ViewModelCommand(
            RemoveSelectedRegistration,
            CanEditSelectedRegistration);
        MoveRegistrationUpCommand = new ViewModelCommand(
            () => MoveSelectedRegistration(-1),
            () => CanEditSelectedRegistration() && SelectedRegistration is { Index: > 0 });
        MoveRegistrationDownCommand = new ViewModelCommand(
            () => MoveSelectedRegistration(1),
            () => CanEditSelectedRegistration() && SelectedRegistration?.Index < MenuCount - 1);
        InitializeSnapshot();
        RebuildRegistrations(selectedId: null);
    }

    public bool CanAddRegistration => Session.CanEdit && !HasUnappliedChanges;
    public bool CanRetargetRegistration => CanEditSelectedRegistration();
    public bool CanDuplicateRegistration =>
        CanAddRegistration &&
        SelectedRegistration is { IsEditableDefinition: true };
    public bool CanExportSelectedMenu =>
        SelectedRegistration is { } selected && !HasUnappliedChanges &&
        (Session.CanEdit || ReadOnlyRegistrationMenu(selected) is not null);

    public override string RevertDescription => "Revert MenuFile draft";

    public override string Name =>
        _snapshot?.Name
        ?? Session.Entry.OriginalName
        ?? string.Empty;

    public int MenuCount => Registrations.Count;
    public bool HasNoRegistrations => MenuCount == 0;

    public IReadOnlyList<MenuFileRegistrationViewModel> Registrations
    {
        get => _registrations;
        private set => SetProperty(ref _registrations, value);
    }

    public MenuFileRegistrationViewModel? SelectedRegistration
    {
        get => _selectedRegistration;
        set
        {
            if (HasUnappliedChanges)
            {
                OnPropertyChanged();
                return;
            }
            if (_isReplacingRegistrations || ReferenceEquals(value, _selectedRegistration))
                return;

            SelectRegistration(value);
            NotifySelectionChanged();
        }
    }

    public ViewModelCommand RemoveRegistrationCommand { get; }
    public ViewModelCommand MoveRegistrationUpCommand { get; }
    public ViewModelCommand MoveRegistrationDownCommand { get; }

    public override IReadOnlyList<AssetEditorProperty> EditorProperties =>
    [
        new("Registrations", MenuCount.ToString("N0")),
        new("Selected", SelectedRegistration?.Name ?? "None"),
        new("Access", MenuPresentationText.AuthorityText(
            Resolution,
            Designer.IsEditable))
    ];

    public MenuDefAsset CaptureSelectedMenuForPackage()
    {
        if (!CanExportSelectedMenu || SelectedRegistration is not { } selected)
        {
            throw new InvalidOperationException(
                "Select a Menu registration and apply staged changes before exporting it.");
        }
        if (ReadOnlyRegistrationMenu(selected) is { } menu)
            return menu;
        if (RowIdentity is not { } rowIdentity)
            throw new InvalidOperationException("This MenuFile has no editable target row.");
        return Coordinator.CaptureMenuFileRegistrationForPackage(
            rowIdentity, selected.Id);
    }

    private MenuDefAsset? ReadOnlyRegistrationMenu(MenuFileRegistrationViewModel selected)
    {
        if (Session.Mode != WorkspaceAssetAccess.ReadOnly || Session.Definition is not MenuFileAsset file)
            return null;
        var registration = file.Menus[selected.Index];
        var physical = registration.SourceMenu;
        var menu = physical?.Window.Name is { } name && !name.StartsWith(',') ? physical : registration.CanonicalMenu;
        return menu?.Window.Name is { } resolved && !resolved.StartsWith(',') && SameLogicalName(resolved, selected.MenuName)
            ? menu : null;
    }

    public void ReportPackageOperation(string message) => StatusMessage = message;

    public void RegisterImportedMenu(string menuName)
    {
        if (Registrations.Any(registration => SameLogicalName(registration.MenuName, menuName)))
            StatusMessage = $"Menu '{menuName}' is already registered in this MenuFile.";
        else if (!CanAddRegistration)
            StatusMessage = $"Apply staged changes, then use Add menu to register '{menuName}'.";
        else if (Coordinator.ResolveMenu(menuName).Kind == MenuAuthorityResolutionKind.Unavailable)
            StatusMessage = $"The destination still needs the definition for '{menuName}'. Import the menu with Replace existing, then register it.";
        else
            AddExistingMenu(menuName);
    }

    public void AddExistingMenu(string menuName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(menuName);
        ApplyStructuralEdit(new AddExistingMenuRegistrationEdit(menuName, SelectedRegistration?.Index + 1));
    }

    public void RetargetSelectedRegistration(string menuName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(menuName);
        if (SelectedRegistration is not { } selected)
            throw new InvalidOperationException("No MenuFile registration is selected.");
        if (SameLogicalName(selected.MenuName, menuName))
        {
            StatusMessage = $"This registration already points to '{menuName}'.";
            return;
        }
        ApplyStructuralEdit(new RetargetMenuFileRegistrationEdit(
            selected.Id,
            menuName));
    }

    public bool WouldDiscardInlineDefinitionOnRetarget(string menuName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(menuName);
        return SelectedRegistration is
            {
                IsEditableDefinition: true,
                MenuName: { } currentName
            } && !SameLogicalName(currentName, menuName);
    }

    public string? ValidateNewMenuName(string menuName) =>
        Coordinator.ValidateNewMenuName(menuName);

    public void DuplicateSelectedRegistration(string menuName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(menuName);
        if (SelectedRegistration is not
            {
                IsEditableDefinition: true
            } selected)
        {
            throw new InvalidOperationException(
                "Select an inline Menu definition to duplicate.");
        }

        ApplyStructuralEdit(new DuplicateMenuFileRegistrationEdit(
            selected.Id, menuName, selected.Index + 1));
    }

    protected override void RevertDraft()
    {
        if (RowIdentity is not { } rowIdentity)
            return;

        MenuRegistrationId? selectedId = SelectedRegistration?.Id;
        MenuFileRevertResult result = RunCoordinator(() =>
            Coordinator.RevertMenuFile(rowIdentity));
        if (IsDisposed)
            return;
        _snapshot = result.MenuFile;
        RebuildRegistrations(selectedId);
        StatusMessage = result.Changed
            ? "MenuFile changes reverted."
            : "No changes to revert.";
    }

    private void InitializeSnapshot()
    {
        if (RowIdentity is { } rowIdentity)
        {
            _snapshot = Coordinator.ReadMenuFile(rowIdentity);
            StatusMessage =
                "Select a menu or item to edit.";
            return;
        }

        if (Session.Mode == WorkspaceAssetAccess.ReadOnly)
        {
            try
            {
                _snapshot = MenuFileReadOnlySnapshot
                    .CaptureResolvedProvider(Session)
                    .MenuFile;
                StatusMessage =
                    "Read-only MenuFile from the asset pool.";
            }
            catch (InvalidDataException exception)
            {
                StatusMessage = exception.Message;
                Diagnostics = MenuPresentationText.ProviderDiagnostic(exception);
            }
            return;
        }

        StatusMessage = "The referenced MenuFile could not be found.";
    }

    private MenuEditorSnapshot ApplyRegistrationMenuEdit(
        MenuRegistrationId registrationId,
        MenuEdit edit)
    {
        if (RowIdentity is not { } rowIdentity)
            throw new InvalidOperationException("This MenuFile is read-only.");

        MenuAuthorityResolutionSnapshot expectedResolution =
            Resolution
            ?? throw new InvalidOperationException(
                "The selected Menu has no editable authority resolution.");
        MenuAuthorityEditResult result = RunCoordinator(() =>
            Coordinator.ApplyMenuFileRegistrationEdit(
                rowIdentity,
                registrationId,
                expectedResolution,
                edit));
        Resolution = result.Resolution;
        _snapshot = Coordinator.ReadMenuFile(rowIdentity);
        StatusMessage = result.Changed
            ? "Menu change applied."
            : "This value is already set.";
        NotifyEditorStateChanged();
        OnPropertyChanged(nameof(InspectorSelection));
        return result.Resolution.Menu
            ?? throw new InvalidDataException(
                "The selected Menu authority returned no snapshot.");
    }

    private void ApplyStructuralEdit(MenuFileEdit edit)
    {
        if (!Session.CanEdit || RowIdentity is not { } rowIdentity)
            throw new InvalidOperationException("This MenuFile is read-only.");

        MenuFileRegistrationViewModel? selected = SelectedRegistration;
        MenuFileEditResult result = RunCoordinator(() => Coordinator.ApplyMenuFileEdit(rowIdentity, edit));
        _snapshot = result.MenuFile;

        // The compiler inserts at the requested position and preserves registration order.
        MenuRegistrationId? selectedId = edit switch
        {
            AddExistingMenuRegistrationEdit add =>
                _snapshot.Registrations[add.InsertIndex ?? (_snapshot.Registrations.Count - 1)].Id,
            DuplicateMenuFileRegistrationEdit { InsertIndex: { } index } => _snapshot.Registrations[index].Id,
            _ => selected?.Id
        };
        RebuildRegistrations(selectedId);
        StatusMessage = edit switch
        {
            AddExistingMenuRegistrationEdit add when result.Changed => $"Added Menu registration '{add.MenuName}'.",
            AddExistingMenuRegistrationEdit add => $"Menu '{add.MenuName}' is already registered.",
            DuplicateMenuFileRegistrationEdit duplicate => $"Duplicated Menu '{selected?.Name}' as '{duplicate.NewMenuName}'.",
            _ => result.Changed ? "Menu registrations updated." : "No registration changes to apply."
        };
    }

    private void RemoveSelectedRegistration()
    {
        if (SelectedRegistration is not { } selected)
            return;
        ApplyStructuralEdit(new RemoveMenuFileRegistrationEdit(selected.Id));
    }

    private void MoveSelectedRegistration(int offset)
    {
        if (SelectedRegistration is { } selected)
            ApplyStructuralEdit(new MoveMenuFileRegistrationEdit(selected.Id, selected.Index + offset));
    }

    protected override bool CanRevert() =>
        Session.CanEdit &&
        !HasUnappliedChanges &&
        _canRevertWithoutSplittingAuthority &&
        Session.HasUnsavedChanges;

    private bool CanEditSelectedRegistration() =>
        CanAddRegistration && SelectedRegistration is not null;

    private void RebuildRegistrations(MenuRegistrationId? selectedId)
    {
        IReadOnlyList<MenuFileRegistrationViewModel> registrations =
            Array.AsReadOnly(
                (_snapshot?.Registrations ?? [])
                .Select(value => new MenuFileRegistrationViewModel(value))
                .ToArray());
        _isReplacingRegistrations = true;
        try
        {
            Registrations = registrations;
        }
        finally
        {
            _isReplacingRegistrations = false;
        }
        MenuFileRegistrationViewModel? selection = selectedId is { } id
            ? registrations.FirstOrDefault(value => value.Id == id)
            : null;
        if (selection is null && registrations.Count > 0)
        {
            int index = selectedId is not null ? SelectedRegistration?.Index ?? 0 : 0;
            selection = registrations[Math.Min(index, registrations.Count - 1)];
        }
        if (!HasUnappliedChanges)
            SelectRegistration(selection);
        OnPropertyChanged(nameof(MenuCount));
        OnPropertyChanged(nameof(HasNoRegistrations));
        NotifyEditorStateChanged();
    }

    private void SelectRegistration(MenuFileRegistrationViewModel? registration)
    {
        bool preserveSelection = registration is not null && registration.Id == _selectedRegistration?.Id;
        SetProperty(ref _selectedRegistration, registration, nameof(SelectedRegistration));

        string? menuName = registration?.MenuName;
        Resolution = string.IsNullOrWhiteSpace(menuName) ? null : Coordinator.ResolveMenu(menuName);
        Func<MenuEdit, MenuEditorSnapshot>? apply = null;
        if (registration is not null && Session.CanEdit && Resolution?.CanEdit == true)
            apply = edit => ApplyRegistrationMenuEdit(registration.Id, edit);

        AttachDesigner(
            Resolution?.Menu ?? registration?.Snapshot.Menu,
            apply,
            _snapshot?.Registrations,
            preserveSelection);
    }

    protected override void RefreshFromCoordinator(TargetZoneRowIdentity rowIdentity)
    {
        _snapshot = Coordinator.ReadMenuFile(rowIdentity);
        RebuildRegistrations(SelectedRegistration?.Id);
        StatusMessage = "Menu registrations refreshed.";
    }

    protected override void ClearDocument()
    {
        _snapshot = null;
        RebuildRegistrations(null);
    }

    private void NotifyEditorStateChanged()
    {
        _canRevertWithoutSplittingAuthority = _snapshot is not null &&
            Session.CanEdit && RowIdentity is { } rowIdentity && Coordinator.CanRevertMenuFile(rowIdentity);
        if (_snapshot is not null && Session.IsDraftOpen)
            Session.RefreshValidation();
        OnPropertyChanged(nameof(Name));
        NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        if (_snapshot is not null)
            RefreshValidation(Session.IsDraftOpen ? Session.Validation.Issues : []);
        else if (Session.CanEdit)
            Diagnostics = [];
        OnPropertyChanged(nameof(EditorProperties));
        NotifyCommandsChanged();
    }

    protected override void NotifyCommandsChanged()
    {
        base.NotifyCommandsChanged();
        OnPropertyChanged(nameof(CanAddRegistration));
        OnPropertyChanged(nameof(CanRetargetRegistration));
        OnPropertyChanged(nameof(CanDuplicateRegistration));
        OnPropertyChanged(nameof(CanExportSelectedMenu));
        RemoveRegistrationCommand.RaiseCanExecuteChanged();
        MoveRegistrationUpCommand.RaiseCanExecuteChanged();
        MoveRegistrationDownCommand.RaiseCanExecuteChanged();
    }

    private static bool SameLogicalName(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(
            XAssetStableIdentity.NormalizeLookupName(left),
            XAssetStableIdentity.NormalizeLookupName(right),
            StringComparison.Ordinal);
}
