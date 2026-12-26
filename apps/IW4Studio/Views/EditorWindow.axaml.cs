using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IW4.Studio.Desktop.Editors;
using IW4.Studio.Desktop.Editors.Gsc;
using IW4.Studio.Desktop.Editors.Shader;
using IW4.Studio.Desktop.Lifecycle;
using IW4.Studio.Desktop.Rendering;
using IW4.Studio.Desktop.Themes;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Desktop.Workbench.Composition;
using IW4.Studio.Desktop.Workbench.Tools;
using IW4.Studio.Desktop.Workbench.Tools.ConsoleOutput;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Views;

public sealed partial class EditorWindow : Window
{
    private readonly DestructiveNavigationCoordinator _navigationCoordinator;
    private readonly IUnsavedChangesDialog _unsavedChangesDialog;
    private readonly TransactionalSaveAsService _saveAsService = new();
    private readonly LivePreviewDeviceCache _previewDevices = new();
    private FastFileRenderViewService? _renderViewService;
    private Task? _renderViewServiceDisposal;
    private StudioWorkbenchViewModel? _workbench;
    private GscEngineReferenceWindow? _gscEngineReferenceWindow;
    private readonly HashSet<MapRenderWindow> _livePreviewWindows = [];
    private bool _clearingRenderCache;
    private int _fileOperationInProgress;
    private int _navigationInProgress;
    private bool _approvedCloseRetry;
    private bool _disposed;

    internal EditorClipboardCommands ClipboardCommands { get; }

    public EditorWindow()
        : this(new DestructiveNavigationCoordinator())
    {
    }

    internal EditorWindow(DestructiveNavigationCoordinator navigationCoordinator)
    {
        _navigationCoordinator = navigationCoordinator ?? throw new ArgumentNullException(nameof(navigationCoordinator));
        InitializeComponent();
        ClipboardCommands = new EditorClipboardCommands(this);
        StudioMenu.Install(this, WindowMenu, ExecuteMenuAction);
        Icon = AppIcon.Create();
        _unsavedChangesDialog = new AvaloniaUnsavedChangesDialog(this);
    }

    internal EditorWindow(
        FastFileWorkspace workspace,
        DestructiveNavigationCoordinator navigationCoordinator)
        : this(navigationCoordinator)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var constructionRollback = new List<Action>();
        try
        {
            var workbench = new StudioWorkbenchViewModel(workspace);
            constructionRollback.Add(workbench.Dispose);
            workbench.LivePreviewRequested += Workbench_LivePreviewRequested;
            constructionRollback.Add(() =>
                workbench.LivePreviewRequested -= Workbench_LivePreviewRequested);
            workbench.EditorTabsCloseRequested +=
                Workbench_EditorTabsCloseRequested;
            constructionRollback.Add(() =>
                workbench.EditorTabsCloseRequested -=
                    Workbench_EditorTabsCloseRequested);
            workbench.EngineBuiltInReferenceRequested +=
                Workbench_EngineBuiltInReferenceRequested;
            constructionRollback.Add(() =>
                workbench.EngineBuiltInReferenceRequested -=
                    Workbench_EngineBuiltInReferenceRequested);
            DataContext = workbench;
            constructionRollback.Add(() =>
            {
                if (ReferenceEquals(DataContext, workbench))
                    DataContext = null;
            });
            Title = $"{Path.GetFileName(workspace.Document.Request.Path)} — IW4 Studio";
            EventHandler closedHandler = (_, _) => DisposeEditor();
            Closed += closedHandler;
            constructionRollback.Add(() => Closed -= closedHandler);
            _workbench = workbench;
        }
        catch
        {
            _workbench = null;
            for (int index = constructionRollback.Count - 1; index >= 0; index--)
            {
                try
                {
                    constructionRollback[index]();
                }
                catch
                {
                    // Construction must report its original failure.
                }
            }

            throw;
        }
    }

    public event Action<EditorWindow>? WelcomeRequested;

    public event Action? AboutRequested;

    public event Action<ThemeMode>? ThemeRequested;

    /// <summary>
    /// Lets the application lifetime distinguish an approved close that can
    /// naturally become an OnLastWindowClose shutdown from Open Another,
    /// which intentionally replaces the main window first.
    /// </summary>
    internal event Action<DestructiveNavigationAction>? ApprovedCloseRequested;

    internal void SetThemeMode(ThemeMode mode)
        => ThemeMenuSelection.Set(this, WindowMenu, mode);

    /// <summary>
    /// Called by the application after the open-another guard has already
    /// authorized replacing this workspace. The token is consumed by exactly
    /// one synchronous Avalonia close retry.
    /// </summary>
    internal void CloseAfterApprovedNavigation(DestructiveNavigationAction action)
    {
        PrepareApprovedCloseRetry();
        ApprovedCloseRequested?.Invoke(action);
        Close();
    }

    /// <summary>
    /// Arms the synchronous close event that Avalonia will issue while an
    /// approved application shutdown is retried.
    /// </summary>
    internal void PrepareApprovedCloseRetry() => _approvedCloseRetry = true;

    internal void DisposeAfterFailedOpen()
    {
        try
        {
            PrepareApprovedCloseRetry();
            Close();
        }
        finally
        {
            DisposeEditor();
        }
    }

    /// <summary>
    /// Routes an application-lifetime shutdown through the same guard used by
    /// every window-originated destructive action.
    /// </summary>
    internal Task<DestructiveNavigationResult> RequestApplicationShutdownAsync(
        Func<Task> shutdownAsync) =>
        RequestNavigationAsync(DestructiveNavigationAction.ApplicationShutdown, shutdownAsync);

    private void RevertWeaponDraftButton_Click(
        object? sender,
        RoutedEventArgs e) =>
        _workbench?.SelectedWeaponEditor?.RevertDraft();

    private void ApplyWeaponDraftButton_Click(
        object? sender,
        RoutedEventArgs e) =>
        _workbench?.SelectedWeaponEditor?.ApplyDraft();

    private void ActivateLivePreview()
    {
        if (_disposed || _workbench is not { } workbench)
            return;

        workbench.ActivateTool(StudioToolIds.LivePreview);
    }

    private async void Workbench_LivePreviewRequested(
        object? sender,
        EventArgs e)
    {
        if (_disposed)
            return;

        if (_renderViewServiceDisposal is { } pendingDisposal)
        {
            try
            {
                await pendingDisposal;
            }
            finally
            {
                if (ReferenceEquals(
                        _renderViewServiceDisposal,
                        pendingDisposal))
                {
                    _renderViewServiceDisposal = null;
                }
            }
        }
        if (_disposed || _workbench is not { } workbench)
            return;

        FastFileRenderViewService renderViewService =
            _renderViewService ??= new FastFileRenderViewService();
        var renderWindow = new MapRenderWindow(
            workbench.Workspace,
            workbench.TargetFileName,
            renderViewService,
            _previewDevices,
            message =>
            {
                if (_disposed) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!_disposed)
                        workbench.ConsoleOutput.Append(
                            ConsoleOutputLevel.Warning,
                            "Live Preview", message);
                });
            });
        _livePreviewWindows.Add(renderWindow);
        renderWindow.Closed += LivePreviewWindow_Closed;
        workbench.ConsoleOutput.Append(
            ConsoleOutputLevel.Information,
            "Live Preview",
            "Opening the loaded map. Workspace edits require saving and reopening the fastfile.");
        renderWindow.Show(this);
    }

    private void LivePreviewWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is not MapRenderWindow renderWindow)
            return;

        renderWindow.Closed -= LivePreviewWindow_Closed;
        _livePreviewWindows.Remove(renderWindow);
        if (_livePreviewWindows.Count != 0)
            return;

        FastFileRenderViewService? renderViewService = _renderViewService;
        _renderViewService = null;
        if (renderViewService is null)
            return;

        if (_disposed)
        {
            renderViewService.Dispose();
            return;
        }

        _renderViewServiceDisposal = Task.Run(renderViewService.Dispose);
    }

    private async void Workbench_EditorTabsCloseRequested(
        object? sender,
        WorkbenchEditorTabsCloseRequestedEventArgs args)
    {
        if (_disposed ||
            _workbench is not { } workbench ||
            !ReferenceEquals(sender, workbench) ||
            Volatile.Read(ref _fileOperationInProgress) != 0)
        {
            return;
        }

        var tabs = args.Tabs;
        await _navigationCoordinator.NavigateAsync(
            workbench.Editor.EditingSession,
            tabs.Count == 1
                ? DestructiveNavigationAction.CloseEditorTab
                : DestructiveNavigationAction.CloseEditorTabs,
            _unsavedChangesDialog,
            () =>
            {
                if (!_disposed && ReferenceEquals(_workbench, workbench))
                {
                    foreach (WorkbenchEditorTabViewModel tab in tabs
                        .OrderBy(tab => ReferenceEquals(
                            tab,
                            workbench.SelectedEditorTab)))
                    {
                        workbench.CloseEditorTab(tab);
                    }
                }
                return Task.CompletedTask;
            },
            countStagedInputs: () => tabs.Count(tab => tab.IsDirty));
    }

    private void Workbench_EngineBuiltInReferenceRequested(
        object? sender,
        GscEngineBuiltInNavigationRequestedEventArgs args)
    {
        if (_disposed)
            return;

        if (_gscEngineReferenceWindow is null)
        {
            _gscEngineReferenceWindow = new GscEngineReferenceWindow(
                args.BuiltIn);
            _gscEngineReferenceWindow.Closed += (_, _) =>
                _gscEngineReferenceWindow = null;
            _gscEngineReferenceWindow.Show(this);
            return;
        }

        _gscEngineReferenceWindow.NavigateTo(args.BuiltIn);
        _gscEngineReferenceWindow.Activate();
    }

    private async void ExecuteMenuAction(StudioMenu.MenuEntry entry)
    {
        switch (entry.Action)
        {
            case StudioMenuAction.SaveAs:
                if (Volatile.Read(ref _navigationInProgress) == 0)
                    await RequestSaveAsAsync(fromNavigation: false);
                break;
            case StudioMenuAction.ValidateMemoryBudget:
                await RequestMemoryValidationAsync();
                break;
            case StudioMenuAction.ExtractZone:
                await RequestExtractZoneAsync();
                break;
            case StudioMenuAction.DumpSourceAssets:
                await RequestDumpSourceAssetsAsync();
                break;
            case StudioMenuAction.OpenAnother:
                await RequestOpenAnotherAsync();
                break;
            case StudioMenuAction.Exit:
                await RequestCloseAsync(DestructiveNavigationAction.Exit);
                break;
            case StudioMenuAction.ClearRenderCache:
                await ClearRenderCacheAsync();
                break;
            case StudioMenuAction.LivePreview:
                ActivateLivePreview();
                break;
            default:
                entry.ExecuteShared(this, AboutRequested, ThemeRequested);
                break;
        }
    }

    private async Task ClearRenderCacheAsync()
    {
        if (_disposed || _clearingRenderCache || _workbench is not { } workbench) return;
        _clearingRenderCache = true;
        var level = ConsoleOutputLevel.Information;
        string status = "Render cache cleared";
        string message = "Render cache cleared. Open previews will continue rendering.";
        try
        {
            await _previewDevices.ClearAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            level = ConsoleOutputLevel.Error;
            status = "Could not clear the render cache. See Console Output.";
            message = $"Could not clear the render cache - {error.Message}";
        }
        finally
        {
            _clearingRenderCache = false;
        }

        if (_disposed) return;
        workbench.ConsoleOutput.Append(level, "Live Preview", message);
        if (_fileOperationInProgress != 0) return;
        ToolbarStatusText.Text = status;
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (!_disposed && ToolbarStatusText.Text == status)
            ToolbarStatusText.Text = null;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_approvedCloseRetry)
        {
            _approvedCloseRetry = false;
            base.OnClosing(e);
            return;
        }

        if (!_disposed && _workbench is not null)
        {
            // Avalonia requires this synchronous boundary to be cancelled
            // before the asynchronous confirmation begins. Reentrant close
            // events are harmless: the coordinator coalesces them.
            e.Cancel = true;
            _ = RequestCloseAsync(DestructiveNavigationAction.WindowClose);
        }

        base.OnClosing(e);
    }

    private Task RequestOpenAnotherAsync() =>
        RequestNavigationAsync(
            DestructiveNavigationAction.OpenAnother,
            () =>
            {
                WelcomeRequested?.Invoke(this);
                return Task.CompletedTask;
            });

    private Task RequestCloseAsync(DestructiveNavigationAction action) =>
        RequestNavigationAsync(
            action,
            () =>
            {
                CloseAfterApprovedNavigation(action);
                return Task.CompletedTask;
            });

    private async Task<DestructiveNavigationResult> RequestNavigationAsync(
        DestructiveNavigationAction action,
        Func<Task> proceedAsync)
    {
        if (_disposed || _workbench is not { } workbench)
            return DestructiveNavigationResult.Cancelled;
        if (Volatile.Read(ref _fileOperationInProgress) != 0)
            return DestructiveNavigationResult.Coalesced;
        if (Interlocked.CompareExchange(
                ref _navigationInProgress,
                1,
                comparand: 0) != 0)
        {
            return DestructiveNavigationResult.Coalesced;
        }

        Control? editorContent = Content as Control;
        bool wasContentEnabled = editorContent?.IsEnabled == true;
        if (editorContent is not null)
            editorContent.IsEnabled = false;

        try
        {
            return await _navigationCoordinator.NavigateAsync(
                workbench.Editor.EditingSession,
                action,
                _unsavedChangesDialog,
                proceedAsync,
                countStagedInputs: () => workbench.PendingInputCount,
                saveAsync: () => RequestSaveAsAsync(fromNavigation: true),
                countAdditionalChanges: () => workbench.OpenEditorTabs.Count(tab =>
                    tab.IsDirty && tab.CatalogEditor?.HostedViewModel is ShaderEditorViewModel));
        }
        finally
        {
            if (!_disposed && editorContent is not null)
                editorContent.IsEnabled = wasContentEnabled;
            Volatile.Write(ref _navigationInProgress, 0);
        }
    }

    private async Task RequestMemoryValidationAsync()
    {
        if (_disposed || _workbench is not { } workbench ||
            Volatile.Read(ref _navigationInProgress) != 0 ||
            Interlocked.CompareExchange(ref _fileOperationInProgress, 1, 0) != 0)
            return;

        try
        {
            ToolbarStatusText.Text = "Checking memory budget";
            await workbench.ValidateMemoryBudgetAsync();
        }
        finally
        {
            Volatile.Write(ref _fileOperationInProgress, 0);
            if (!_disposed) ToolbarStatusText.Text = null;
        }
    }

    private Task<WorkspaceSaveStatus> RequestSaveAsAsync(bool fromNavigation)
    {
        if (_disposed || _workbench is not { } workbench ||
            Interlocked.CompareExchange(ref _fileOperationInProgress, 1, 0) != 0)
            return Task.FromResult(WorkspaceSaveStatus.Cancelled);
        return RequestSaveAsCoreAsync(workbench, fromNavigation);
    }

    private async Task<WorkspaceSaveStatus> RequestSaveAsCoreAsync(
        StudioWorkbenchViewModel workbench, bool fromNavigation)
    {
        string originalTitle = Title ?? "IW4 Studio";
        void ShowProgress(string message)
        {
            Title = $"{originalTitle} — {message}";
            ToolbarStatusText.Text = message;
        }

        Control? editorContent = Content as Control;
        bool wasContentEnabled = editorContent?.IsEnabled == true;
        try
        {
            // Destructive navigation has already obtained a discard decision for staged input.
            if (!fromNavigation && workbench.RevealPendingInput())
                return WorkspaceSaveStatus.Failed;

            if (editorContent is not null) editorContent.IsEnabled = false;
            string? destination =
                await SelectSaveDestinationAsync(workbench.TargetFileName);
            if (destination is null || _disposed)
                return WorkspaceSaveStatus.Cancelled;

            ShaderEditorViewModel[] shaders = workbench.OpenEditorTabs
                .Select(tab => tab.CatalogEditor?.HostedViewModel)
                .OfType<ShaderEditorViewModel>().Where(shader => shader.HasUnappliedChanges).ToArray();
            if (shaders.Length != 0)
            {
                ShowProgress("Compiling shaders");
                var failure = await ShaderEditorViewModel.CompilePendingAsync(
                    shaders, workbench.Editor.EditingSession.CancellationToken);
                if (_disposed) return WorkspaceSaveStatus.Cancelled;
                if (failure is { } error)
                {
                    workbench.SelectedEditorTab = workbench.OpenEditorTabs.FirstOrDefault(tab =>
                        ReferenceEquals(tab.CatalogEditor?.HostedViewModel, error.Editor));
                    await ShowSaveResultAsync(false, [error.Message]);
                    return WorkspaceSaveStatus.Failed;
                }
            }

            // An outstanding import can finish while the picker or compiler is open.
            if (!fromNavigation && workbench.RevealPendingInput())
                return WorkspaceSaveStatus.Failed;

            var progress = new Progress<SaveAsProgress>(value => ShowProgress(value.Message));
            SaveAsResult result = await Task.Run(() => _saveAsService.SaveAs(
                workbench.Editor.EditingSession,
                new SaveAsRequest(destination, AllowOverwrite: true),
                progress,
                workbench.Editor.EditingSession.CancellationToken));
            workbench.RefreshAfterSave();
            workbench.LogSaveResult(result);
            if (!result.Succeeded && !_disposed)
            {
                await ShowSaveResultAsync(
                    result.Cancelled,
                    result.Diagnostics);
            }

            return result.Succeeded
                ? WorkspaceSaveStatus.Succeeded
                : result.Cancelled
                    ? WorkspaceSaveStatus.Cancelled
                    : WorkspaceSaveStatus.Failed;
        }
        catch (OperationCanceledException)
        {
            return WorkspaceSaveStatus.Cancelled;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or ArgumentException)
        {
            if (!_disposed) await ShowSaveResultAsync(false, [error.Message]);
            return WorkspaceSaveStatus.Failed;
        }
        finally
        {
            Volatile.Write(ref _fileOperationInProgress, 0);
            if (!_disposed)
            {
                Title = originalTitle;
                ToolbarStatusText.Text = null;
                if (editorContent is not null) editorContent.IsEnabled = wasContentEnabled;
            }
        }
    }

    private async Task<string?> SelectSaveDestinationAsync(string suggestedFileName)
    {
        try
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save validated IW4 fastfile as",
                SuggestedFileName = SaveFilePickerName.WithoutDefaultExtension(
                    suggestedFileName,
                    "ff"),
                DefaultExtension = "ff",
                ShowOverwritePrompt = true,
                FileTypeChoices =
                [
                    new FilePickerFileType("IW4 fastfiles") { Patterns = ["*.ff"] },
                    FilePickerFileTypes.All
                ]
            });
            if (file is null) return null;
            return file.TryGetLocalPath() ??
                throw new NotSupportedException("Choose a local folder so Studio can validate and replace the fastfile.");
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task RequestExtractZoneAsync()
    {
        if (_disposed || _workbench is not { } workbench)
            return;

        try
        {
            string filePrefix = Path.GetFileNameWithoutExtension(
                workbench.TargetFileName);
            IStorageFile? destination = await StorageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Extract the originally loaded IW4 zone",
                    SuggestedFileName = filePrefix,
                    DefaultExtension = "zone",
                    ShowOverwritePrompt = true,
                    FileTypeChoices =
                    [
                        new FilePickerFileType("IW4 zone files")
                        {
                            Patterns = ["*.zone"]
                        },
                        FilePickerFileTypes.All
                    ]
                });
            if (destination is null || _disposed)
                return;

            string path = destination.TryGetLocalPath() ??
                throw new NotSupportedException("Choose a local folder so Studio can safely replace the extracted zone.");
            if (_saveAsService.TargetsOpenFastFile(workbench.Workspace, path))
                throw new InvalidOperationException("Choose a different file. Extract Zone cannot overwrite the open fastfile.");

            await AssetExportFile.WriteAsync(destination, workbench.Workspace.LoadedZone.DecodedZone);
            workbench.ConsoleOutput.Append(
                ConsoleOutputLevel.Information,
                "Extract Zone",
                $"Extracted the originally loaded zone to '{destination.Name}'.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (_disposed)
                return;

            workbench.ConsoleOutput.Append(
                ConsoleOutputLevel.Error,
                "Extract Zone",
                $"Zone extraction failed: {exception.Message}");
            if (workbench.DockLayout.State.Bottom.ActiveToolId !=
                StudioToolIds.ConsoleOutput)
            {
                _ = workbench.ActivateTool(StudioToolIds.ConsoleOutput);
            }
        }
    }

    private async Task RequestDumpSourceAssetsAsync()
    {
        if (_disposed || _workbench is not { } workbench)
            return;

        string? destinationDirectory = await SelectSourceDumpDirectoryAsync();
        if (destinationDirectory is null || _disposed)
            return;

        await workbench.DumpSourceAssetsAsync(destinationDirectory);
    }

    private async Task<string?> SelectSourceDumpDirectoryAsync()
    {
        try
        {
            IReadOnlyList<IStorageFolder> folders =
                await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Choose a folder for applied source assets",
                    AllowMultiple = false
                });
            string? destinationDirectory = folders.Count == 0
                ? null
                : folders[0].TryGetLocalPath();
            return string.IsNullOrWhiteSpace(destinationDirectory)
                ? null
                : destinationDirectory;
        }
        catch
        {
            return null;
        }
    }

    private async Task ShowSaveResultAsync(
        bool cancelled,
        IReadOnlyList<string> diagnostics)
    {
        var window = new Window
        {
            Title = cancelled ? "Save As cancelled" : "Save As blocked",
            Width = 620,
            MinWidth = 400,
            SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = new Button
        {
            Content = "Close",
            MinWidth = 80,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
            IsCancel = true
        };
        close.Click += (_, _) => window.Close();
        Grid.SetRow(close, 1);
        window.Content = new Grid
        {
            Margin = new Thickness(24),
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 320,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = new SelectableTextBlock
                    {
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        Text = string.Join(Environment.NewLine, diagnostics.DefaultIfEmpty("No further details are available."))
                    }
                },
                close
            }
        };
        await window.ShowDialog(this);
    }

    private void DisposeEditor()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (MapRenderWindow livePreviewWindow in
            _livePreviewWindows.ToArray())
        {
            try
            {
                livePreviewWindow.Close();
            }
            catch
            {
                // One child window cannot block workspace disposal.
            }
        }
        _livePreviewWindows.Clear();
        _previewDevices.Dispose();
        _renderViewService?.Dispose();
        _renderViewService = null;
        _renderViewServiceDisposal?.GetAwaiter().GetResult();
        _renderViewServiceDisposal = null;
        _gscEngineReferenceWindow?.Close();
        _gscEngineReferenceWindow = null;
        if (_workbench is not null)
        {
            _workbench.LivePreviewRequested -=
                Workbench_LivePreviewRequested;
            _workbench.EditorTabsCloseRequested -=
                Workbench_EditorTabsCloseRequested;
            _workbench.EngineBuiltInReferenceRequested -=
                Workbench_EngineBuiltInReferenceRequested;
            _workbench.Dispose();
            _workbench = null;
        }
    }
}
