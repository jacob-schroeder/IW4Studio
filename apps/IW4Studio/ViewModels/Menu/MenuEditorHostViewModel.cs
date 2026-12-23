using System.ComponentModel;
using Avalonia.Threading;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Editors.Inspector;
using IW4.Studio.Desktop.Rendering;
using IW4.Studio.Documents;
using IW4.Studio.Documents.MenuEditing;

namespace IW4.Studio.Desktop.ViewModels.Menu;

internal abstract class MenuEditorHostViewModel : ObservableObject,
    IAssetEditorProperties, IAssetEditorPropertiesRevealSource,
    IAssetEditorInspectorSource, IAssetEditorDiagnostics,
    IAssetEditorStagingState, IDisposable
{
    private readonly IMenuPreviewMaterialResolver _materialResolver;
    private readonly IMenuTextResourceResolver _textResourceResolver;
    private readonly Func<XAssetType, string?, bool>? _isAssetReferenceResolved;
    private MenuDesignerViewModel? _designer;
    private IReadOnlyList<AssetValidationIssue> _diagnostics = [];
    private string _statusMessage = string.Empty;
    private bool _pendingCoordinatorRefresh;
    private int _coordinatorMutationDepth;

    protected MenuEditorHostViewModel(
        XAssetType assetType,
        AssetEditorSession session,
        MenuEditingCoordinator coordinator,
        IMenuPreviewMaterialResolver materialResolver,
        IMenuTextResourceResolver textResourceResolver,
        Func<XAssetType, string?, bool>? isAssetReferenceResolved)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        Coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _materialResolver = materialResolver ?? throw new ArgumentNullException(nameof(materialResolver));
        _textResourceResolver = textResourceResolver ?? throw new ArgumentNullException(nameof(textResourceResolver));
        _isAssetReferenceResolved = isAssetReferenceResolved;
        if (session.Entry.AssetType != assetType)
            throw new InvalidDataException($"The {assetType} view model can host only {assetType} editor sessions.");
        if (coordinator.DocumentId != session.Workspace.Document.DocumentId)
            throw new InvalidOperationException("The Menu coordinator belongs to another editing document.");

        PropertySectionName = assetType.ToString();
        RevertCommand = new ViewModelCommand(RevertDraft, CanRevert);
    }

    protected AssetEditorSession Session { get; }
    protected MenuEditingCoordinator Coordinator { get; }
    protected TargetZoneRowIdentity? RowIdentity => Session.RowIdentity;
    protected MenuAuthorityResolutionSnapshot? Resolution { get; set; }
    protected bool IsDisposed { get; private set; }
    internal MenuEditorDialogRequests Dialogs { get; } = new();

    public abstract string RevertDescription { get; }
    public abstract string Name { get; }
    public string PropertySectionName { get; }
    public abstract IReadOnlyList<AssetEditorProperty> EditorProperties { get; }
    public ViewModelCommand RevertCommand { get; }
    public MenuDesignerViewModel Designer => _designer ??
        throw new InvalidOperationException("The Menu designer has not been attached.");
    public InspectorSelectionViewModel? InspectorSelection => Designer.InspectorSelection;
    public bool HasUnappliedChanges => _designer?.HasStagedInput == true;
    public event EventHandler? PropertiesRevealRequested;

    public string StatusMessage
    {
        get => _statusMessage;
        protected set => SetProperty(ref _statusMessage, value);
    }

    public IReadOnlyList<AssetValidationIssue> Diagnostics
    {
        get => _diagnostics;
        protected set => SetProperty(ref _diagnostics, value);
    }

    protected abstract bool CanRevert();
    protected abstract void RevertDraft();
    protected abstract void RefreshFromCoordinator(TargetZoneRowIdentity rowIdentity);
    protected abstract void ClearDocument();

    internal void RequestPropertiesReveal() =>
        PropertiesRevealRequested?.Invoke(this, EventArgs.Empty);

    protected void AttachDesigner(
        MenuEditorSnapshot? snapshot,
        Func<MenuEdit, MenuEditorSnapshot>? apply,
        IReadOnlyList<MenuFileRegistrationSnapshot>? registrations = null,
        bool preserveSelection = false)
    {
        var designer = new MenuDesignerViewModel(
            snapshot,
            apply,
            apply is null ? null : Dialogs.SelectAsset,
            _materialResolver,
            _textResourceResolver,
            () => Resolution?.CanEdit == true,
            _isAssetReferenceResolved,
            Dialogs.EditItemBehavior,
            Dialogs.EditMenuBehavior,
            Coordinator,
            registrations);
        if (_designer is { } previous)
        {
            if (preserveSelection)
            {
                MenuOutlineNodeViewModel? node = previous.SelectedNode;
                designer.RestoreExpandedNodeKeys(previous.CaptureExpandedNodeKeys());
                designer.RestoreSelection(node?.NodeId, node?.Kind, node?.ItemIndex);
            }
            DetachDesigner(previous);
        }
        else if (RowIdentity is not null)
        {
            Coordinator.Changed += Coordinator_Changed;
        }

        _designer = designer;
        designer.PropertyChanged += Designer_PropertyChanged;
        designer.PropertiesRevealRequested += Designer_PropertiesRevealRequested;
        OnPropertyChanged(nameof(Designer));
        OnPropertyChanged(nameof(InspectorSelection));
        OnPropertyChanged(nameof(HasUnappliedChanges));
    }

    private void DetachDesigner(MenuDesignerViewModel designer)
    {
        designer.PropertyChanged -= Designer_PropertyChanged;
        designer.PropertiesRevealRequested -= Designer_PropertiesRevealRequested;
        designer.Dispose();
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        Coordinator.Changed -= Coordinator_Changed;
        DetachDesigner(Designer);
    }

    private void Designer_PropertiesRevealRequested(object? sender, EventArgs e) =>
        RequestPropertiesReveal();

    protected virtual void Designer_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MenuDesignerViewModel.InspectorSelection))
            OnPropertyChanged(nameof(InspectorSelection));
        if (args.PropertyName == nameof(MenuDesignerViewModel.HasStagedInput))
        {
            OnPropertyChanged(nameof(HasUnappliedChanges));
            NotifyCommandsChanged();
            if (!HasUnappliedChanges && _pendingCoordinatorRefresh)
                RefreshDocument();
        }
    }

    protected virtual void NotifyCommandsChanged() => RevertCommand.RaiseCanExecuteChanged();

    private void Coordinator_Changed(object? sender, MenuEditingCoordinatorChangedEventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Coordinator_Changed(sender, args));
            return;
        }

        // Authority resolutions carry the document-wide revision. Even a change
        // to another menu invalidates this one, but staged input must survive.
        if (IsDisposed || _coordinatorMutationDepth != 0)
            return;
        if (HasUnappliedChanges)
        {
            _pendingCoordinatorRefresh = true;
            StatusMessage =
                "This document changed in another editor. Reset the value in Properties before applying it again.";
            return;
        }

        RefreshDocument();
    }

    private void RefreshDocument()
    {
        if (RowIdentity is not { } rowIdentity)
            return;
        try
        {
            RefreshFromCoordinator(rowIdentity);
            _pendingCoordinatorRefresh = false;
        }
        catch (Exception exception) when (exception is
                   KeyNotFoundException or InvalidOperationException or InvalidDataException)
        {
            ClearDocument();
            StatusMessage = exception.Message;
        }
    }

    protected T RunCoordinator<T>(Func<T> action)
    {
        _coordinatorMutationDepth++;
        try
        {
            return action();
        }
        finally
        {
            _coordinatorMutationDepth--;
        }
    }

    protected void RefreshValidation(IReadOnlyList<AssetValidationIssue>? fileIssues = null)
    {
        var issues = new List<AssetValidationIssue>();
        if (fileIssues is not null)
            issues.AddRange(fileIssues);
        if (Resolution is { } resolution)
        {
            issues.AddRange(resolution.OwnerValidationIssues);
            foreach (var issue in resolution.Issues)
                issues.Add(new AssetValidationIssue("menu.authority", issue.Message, AssetValidationSeverity.Error));
        }
        Diagnostics = AssetValidationIssue.DistinctIssues(issues);
    }
}
