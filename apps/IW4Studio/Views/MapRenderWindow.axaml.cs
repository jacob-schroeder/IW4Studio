using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using IW4.Render;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Documents;
using IW4.Studio.Desktop.Rendering;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Builds a render scene from the immutable loaded workspace, then hands it
/// to the platform's native Silk.NET-backed rendering surface.
/// </summary>
public sealed partial class MapRenderWindow : Window
{
    private readonly FastFileWorkspace? _workspace;
    private readonly FastFileRenderViewService? _renderViewService;
    private readonly Action<string>? _previewDiagnostic;
    private readonly LivePreviewDeviceCache? _devices;
    private readonly CancellationTokenSource _buildWaitCancellation = new();
    private bool _acceptBuildProgress;
    private NativeMapRenderWindow? _nativeRenderWindow;
    private bool _closed;
    private bool _nativeRendererFailed;

    public MapRenderWindow()
    {
        InitializeComponent();
        Icon = AppIcon.Create();
        StatusHeading.Text = "Preparing Live Preview";
        StatusMessage.Text = "Building the IW4 scene from the loaded workspace…";
        Opened += MapRenderWindow_Opened;
        Closed += MapRenderWindow_Closed;
    }

    internal MapRenderWindow(
        FastFileWorkspace workspace,
        string documentName,
        FastFileRenderViewService renderViewService,
        LivePreviewDeviceCache devices,
        Action<string>? previewDiagnostic)
        : this()
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        ArgumentNullException.ThrowIfNull(renderViewService);
        _workspace = workspace;
        _renderViewService = renderViewService;
        _devices = devices;
        _previewDiagnostic = previewDiagnostic;
        Title = $"Live Preview - {documentName}";
    }

    private async void MapRenderWindow_Opened(object? sender, EventArgs e)
    {
        Opened -= MapRenderWindow_Opened;
        if (_workspace is not { } workspace || _renderViewService is not { } renderViewService ||
            _devices is not { } devices)
        {
            ShowStatus(
                "No workspace is loaded",
                "Open a fastfile in IW4 Studio before starting Live Preview.");
            return;
        }

        NativeMapRenderWindow? native = null;
        try
        {
            var token = _buildWaitCancellation.Token;
            workspace = await renderViewService.PrepareWorkspaceAsync(workspace, token);
            if (_closed)
                return;
            native = new NativeMapRenderWindow(devices, workspace, _previewDiagnostic);
            LivePreviewDebugDump.Write(
                $"Live Preview scene build started; " +
                $"targetZone={workspace.LoadedZone.Zone.Name}");
            _acceptBuildProgress = true;
            RenderViewSceneBuildResult result;
            try
            {
                var warmup = new MapPipelineWarmup();
                async Task<RenderViewSceneBuildResult> BuildAsync()
                {
                    try
                    {
                        return await renderViewService.BuildSceneAsync(workspace, UpdateBuildProgress,
                            OperatingSystem.IsMacOS() ? warmup.Publish : null, token);
                    }
                    finally
                    {
                        warmup.Complete();
                    }
                }
                var build = BuildAsync();
                if (!build.IsCompletedSuccessfully || build.Result.IsRenderable)
                    await Task.WhenAll(build, native.PrepareAsync(build, warmup, token));
                result = await build;
            }
            finally
            {
                _acceptBuildProgress = false;
            }
            LivePreviewDebugDump.Write(
                $"Live Preview scene build completed; " +
                $"renderable={result.IsRenderable}");
            if (_closed)
                return;

            if (!result.IsRenderable)
            {
                LivePreviewDebugDump.Write(
                    $"Live Preview scene is not renderable: " +
                    $"{result.NonRenderableReason}");
                ShowStatus(
                    "Map rendering is unavailable",
                    result.NonRenderableReason ??
                    "This fastfile does not contain map assets that can be rendered.");
                return;
            }

            if (!_closed)
                await StartNativeRendererAsync(native, result.Scene, result.InitialCamera, result.PlayerStarts);
        }
        catch (OperationCanceledException) when (_closed)
        {
            return;
        }
        catch (Exception exception)
        {
            LivePreviewDebugDump.Write(
                $"Live Preview scene preparation failed: {exception}");
            if (!_closed)
            {
                ShowStatus(
                    "Could not prepare Live Preview",
                    exception.Message);
            }
        }
        finally
        {
            // Preparation owns the hidden window until the worker has stopped,
            // including when the user closes this dialog during warmup.
            if (native is not null && !ReferenceEquals(_nativeRenderWindow, native))
                native.Dispose();
        }
    }

    private void UpdateBuildProgress(string progress)
    {
        LivePreviewDebugDump.Write($"Live Preview scene progress: {progress}");
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && _acceptBuildProgress)
                    StatusMessage.Text = progress;
            });
        }
        catch (InvalidOperationException exception)
        {
            // A shutting-down dispatcher must not fault a shared scene build.
            LivePreviewDebugDump.Write($"Could not post Live Preview progress: {exception}");
        }
    }

    private async Task StartNativeRendererAsync(
        NativeMapRenderWindow nativeRenderWindow,
        IW4.Render.MapRenderScene scene,
        RenderCamera initialCamera,
        IReadOnlyList<RenderCamera> playerStarts)
    {
        ShowStatus(
            "Starting Live Preview",
            "Preparing WebGPU shaders and uploading map geometry…");
        LivePreviewDebugDump.Write(
            $"Live Preview native startup began; " +
            $"backend=WebGPU; scene={scene.Name}");
        try
        {
            Func<string, Task> copyTextAsync = text =>
                Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
            LivePreviewDebugDump.Write(
                "Live Preview native Show entered");
            await nativeRenderWindow.ShowAsync(scene, initialCamera, playerStarts, copyTextAsync, _buildWaitCancellation.Token);
            LivePreviewDebugDump.Write(
                "Live Preview native Show completed");
            nativeRenderWindow.Failed += NativeRenderWindow_Failed;
            nativeRenderWindow.Stopped += NativeRenderWindow_Stopped;
            _nativeRenderWindow = nativeRenderWindow;
            Hide();
        }
        catch (OperationCanceledException) when (_closed)
        {
            return;
        }
        catch (Exception exception)
        {
            LivePreviewDebugDump.Write(
                $"Live Preview native startup failed: {exception}");
            _nativeRendererFailed = true;
            if (!_closed)
                ShowStatus("Could not start Live Preview", exception.Message);
        }
    }

    private void NativeRenderWindow_Failed(object? sender, Exception exception)
    {
        LivePreviewDebugDump.Write(
            $"Live Preview native renderer failed: {exception}");
        _nativeRendererFailed = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
                return;

            Show();
            ShowStatus("Map rendering stopped", exception.Message);
        });
    }

    private void NativeRenderWindow_Stopped(object? sender, EventArgs e)
    {
        LivePreviewDebugDump.Write(
            "Live Preview native renderer stopped");
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && !_nativeRendererFailed)
                Close();
        });
    }

    private void MapRenderWindow_Closed(object? sender, EventArgs e)
    {
        LivePreviewDebugDump.Write(
            "Live Preview preparation window closed");
        _closed = true;
        _buildWaitCancellation.Cancel();
        _buildWaitCancellation.Dispose();
        _nativeRenderWindow?.Dispose();
        _nativeRenderWindow = null;
    }

    private void ShowStatus(string heading, string message)
    {
        StatusHeading.Text = heading;
        StatusMessage.Text = message;
        StatusOverlay.IsVisible = true;
    }
}
