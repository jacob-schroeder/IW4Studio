using System.ComponentModel;
using Avalonia.Controls;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.ViewModels;

/// <summary>
/// One catalog editor host. Releasing it closes only the visual editor session;
/// the editing session retains the detached draft for a later reopen.
/// </summary>
public sealed class AssetEditorHostViewModel : ObservableObject
{
    private readonly IAssetEditorStagingState? _staging;
    private bool _isDirty;

    internal AssetEditorHostViewModel(
        AssetExplorerEntryViewModel entry,
        AssetEditorSurface surface,
        AssetEditorViewHost? viewHost,
        long openedAtRevision)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        Surface = surface ?? throw new ArgumentNullException(nameof(surface));
        ViewHost = viewHost;
        OpenedAtRevision = openedAtRevision;
        _staging = viewHost?.ViewModel as IAssetEditorStagingState;
        if (_staging is not null)
        {
            _staging.PropertyChanged += HostedViewModel_PropertyChanged;
            _isDirty = _staging.HasUnappliedChanges;
        }
    }

    public AssetExplorerEntryViewModel Entry { get; }

    public AssetEditorSurface Surface { get; }

    private AssetEditorViewHost? ViewHost { get; }

    public AssetEditorSession? BackendEditor => Surface as AssetEditorSession;

    internal long OpenedAtRevision { get; }

    public Control? HostedView => ViewHost?.View;

    public object? HostedViewModel => ViewHost?.ViewModel;

    public bool HasHostedEditor => HostedView is not null;

    public bool UsesWorkbenchScrollViewer =>
        ViewHost?.UsesWorkbenchScrollViewer != false;

    /// <summary>
    /// True only while the hosted view owns input that has not been applied
    /// to the session draft. Applied document changes are owned by the
    /// workspace and survive closing this visual editor.
    /// </summary>
    public bool IsDirty => _isDirty;

    public string Title => Entry.Name;

    public void Dispose()
    {
        if (_staging is not null)
            _staging.PropertyChanged -= HostedViewModel_PropertyChanged;

        BackendEditor?.Close();
        if (HostedViewModel is IDisposable disposable)
            disposable.Dispose();
    }

    internal void RefreshState() =>
        SetProperty(ref _isDirty, _staging?.HasUnappliedChanges == true, nameof(IsDirty));

    private void HostedViewModel_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (args.PropertyName is null or "" or nameof(IAssetEditorStagingState.HasUnappliedChanges))
            RefreshState();
    }
}
