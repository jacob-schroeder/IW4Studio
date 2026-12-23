using System.ComponentModel;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Rendering;
using IW4.Studio.Documents;
using IW4.Studio.Documents.MenuEditing;

namespace IW4.Studio.Desktop.ViewModels.Menu;

/// <summary>
/// Desktop host for one top-level Menu occurrence. Editable target rows route
/// through the document coordinator so duplicate top-level and inline
/// definitions always share one logical authority.
/// </summary>
internal sealed class MenuEditorViewModel : MenuEditorHostViewModel
{
    public MenuEditorViewModel(
        AssetEditorSession session,
        MenuEditingCoordinator coordinator,
        IMenuPreviewMaterialResolver materialResolver,
        IMenuTextResourceResolver textResourceResolver,
        Func<XAssetType, string?, bool>? isAssetReferenceResolved = null)
        : base(XAssetType.Menu, session, coordinator, materialResolver, textResourceResolver, isAssetReferenceResolved)
    {
        AttachDesigner(InitializeSnapshot(), Session.CanEdit ? ApplyEdit : null);
    }

    private bool IsEditable =>
        Session.CanEdit && Resolution?.CanEdit == true;

    public override string RevertDescription => "Revert this top-level Menu row";

    public override string Name =>
        Designer.Snapshot?.Name
        ?? Session.Entry.OriginalName
        ?? string.Empty;

    public override IReadOnlyList<AssetEditorProperty> EditorProperties =>
    [
        new("Items", Designer.ItemCount.ToString("N0")),
        new("Access", MenuPresentationText.AuthorityText(Resolution, IsEditable)),
        new("Selection", Designer.SelectedNode?.KindText ?? "None")
    ];

    protected override void RevertDraft()
    {
        if (RowIdentity is not { } rowIdentity)
            return;

        MenuAuthorityResolutionSnapshot expectedResolution = Resolution
            ?? throw new InvalidOperationException(
                "This Menu has no authority resolution to revert.");
        MenuAuthorityEditResult result = RunCoordinator(() =>
            Coordinator.RevertTopLevelMenu(
                rowIdentity,
                expectedResolution));
        if (IsDisposed)
            return;
        Resolution = result.Resolution;
        Designer.ReplaceDocument(result.Resolution.Menu);
        RefreshValidation();
        StatusMessage = result.Changed
            ? "Menu changes reverted."
            : "No changes to revert.";
    }

    private MenuEditorSnapshot? InitializeSnapshot()
    {
        if (RowIdentity is { } rowIdentity)
        {
            Resolution = Coordinator.ResolveTopLevelMenu(rowIdentity);
            RefreshValidation();
            StatusMessage = ResolutionStatus(Resolution, IsEditable);
            return Resolution.Menu;
        }

        if (Session.Mode == WorkspaceAssetAccess.ReadOnly)
        {
            try
            {
                MenuEditorSnapshot snapshot = MenuReadOnlySnapshot
                    .CaptureResolvedProvider(Session)
                    .Menu;
                StatusMessage = "This menu is read-only.";
                return snapshot;
            }
            catch (InvalidDataException exception)
            {
                StatusMessage = exception.Message;
                Diagnostics = MenuPresentationText.ProviderDiagnostic(exception);
                return null;
            }
        }

        StatusMessage = "The referenced menu could not be found.";
        return null;
    }

    private MenuEditorSnapshot ApplyEdit(MenuEdit edit)
    {
        if (RowIdentity is not { } rowIdentity || !IsEditable)
            throw new InvalidOperationException("This menu is read-only.");

        MenuAuthorityResolutionSnapshot expectedResolution = Resolution
            ?? throw new InvalidOperationException(
                "This Menu has no editable authority resolution.");
        MenuAuthorityEditResult result = RunCoordinator(() =>
            Coordinator.ApplyTopLevelMenuEdit(
                rowIdentity,
                expectedResolution,
                edit));
        Resolution = result.Resolution;
        RefreshValidation();
        StatusMessage = result.Changed
            ? "Menu change applied."
            : "This value is already set.";
        return result.Resolution.Menu
            ?? throw new InvalidDataException(
                "The edited Menu authority returned no snapshot.");
    }

    protected override bool CanRevert() =>
        Session.CanEdit &&
        !HasUnappliedChanges &&
        Session.HasUnsavedChanges &&
        RowIdentity is { } rowIdentity &&
        Resolution is { } resolution &&
        resolution.Occurrences.Count(occurrence =>
            occurrence.MaterializesDefinition) == 1 &&
        resolution.Owner is
        {
            Kind: MenuAuthorityOccurrenceKind.TopLevelDefinition
        } owner &&
        owner.RowIdentity == rowIdentity;

    protected override void RefreshFromCoordinator(TargetZoneRowIdentity rowIdentity)
    {
        Resolution = Coordinator.ResolveTopLevelMenu(rowIdentity);
        Designer.ReplaceDocument(Resolution.Menu);
        RefreshValidation();
        StatusMessage = ResolutionStatus(Resolution, IsEditable);
    }

    protected override void ClearDocument() => Designer.ReplaceDocument(null);

    protected override void Designer_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        base.Designer_PropertyChanged(sender, args);
        if (args.PropertyName == nameof(MenuDesignerViewModel.SelectedNode))
            OnPropertyChanged(nameof(EditorProperties));
        if (args.PropertyName == nameof(MenuDesignerViewModel.Snapshot))
        {
            OnPropertyChanged(nameof(Name));
            NotifyCommandsChanged();
        }
    }

    private static string ResolutionStatus(
        MenuAuthorityResolutionSnapshot resolution,
        bool canEditHere) => (resolution.Kind, canEditHere) switch
    {
        (MenuAuthorityResolutionKind.Editable, false) when
            resolution.Owner is { } owner =>
            $"This menu is read-only here. Edit its definition in row {owner.RowIdentity.SerializedIndex:N0}.",
        (MenuAuthorityResolutionKind.Editable, true) when resolution.Owner is
            { Kind: MenuAuthorityOccurrenceKind.MenuFileInlineDefinition } owner =>
            $"Editing the menu in MenuFile row {owner.RowIdentity.SerializedIndex:N0}.",
        (MenuAuthorityResolutionKind.Editable, true) =>
            string.Empty,
        (MenuAuthorityResolutionKind.ReadOnlyProvider, _) =>
            "This menu comes from a read-only dependency.",
        (MenuAuthorityResolutionKind.Conflict, _) =>
            "Resolve the conflicting definitions for this menu before editing or saving.",
        _ => "No complete Menu definition is available."
    };
}
