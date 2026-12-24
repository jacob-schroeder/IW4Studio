using Avalonia.Threading;
using IW4.Render;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Lifecycle;
using IW4.Studio.Desktop.Rendering;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>Owns the Silk window's event loop and Avalonia dispatcher lifetime.</summary>
internal sealed class NativeMapRenderWindow : IDisposable
{
    // A zero-delay render-priority timer starves Cocoa events. Input priority
    // lets Avalonia dispatch them without adding a fixed delay to each frame.
    private readonly DispatcherTimer _timer = new(
        OperatingSystem.IsMacOS() ? DispatcherPriority.Input : DispatcherPriority.Render)
    {
        Interval = TimeSpan.Zero
    };
    private readonly LivePreviewDeviceCache _devices;
    private readonly string _sourcePath;
    private NativeMapRenderInteraction? _interaction;
    private readonly NativeMapPerformance _performance = new();
    private readonly Action<string>? _fxDiagnostic;
    private CocoaMetalLayerHost? _layer;
    private LivePreviewDevice? _device;
    private WebGpuMapRenderer? _renderer;
    private int _reportedFxDiagnostics;
    private MapRenderSurfaceExtents _extents;
    private IWindow? _window;
    private bool _closeRequested;
    private bool _disposed;

    internal NativeMapRenderWindow(
        LivePreviewDeviceCache devices,
        string sourcePath,
        Action<string>? fxDiagnostic)
    {
        _fxDiagnostic = fxDiagnostic;
        _devices = devices;
        _sourcePath = sourcePath;
        _timer.Tick += Timer_Tick;
    }

    internal event EventHandler<Exception>? Failed;
    internal event EventHandler? Stopped;

    internal async Task PrepareAsync(Task sceneBuild, MapPipelineWarmup warmup, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IWindow window = CreateWindow();
        _window = window;
        window.Resize += Window_Resize;
        window.FramebufferResize += Window_Resize;
        window.Update += Window_Update;
        window.Render += Window_Render;
        window.Closing += Window_Closing;
        window.Initialize();
        var device = CreateDevice(window);
        _device = device;
        try
        {
            await Task.Run(() => device.WarmAsync(sceneBuild, warmup, cancellationToken), cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or OverflowException or
            NotSupportedException or ArgumentException or InvalidDataException)
        {
            // A rejected prediction must not poison the real scene's device.
            LivePreviewDebugDump.Write($"Could not prepare cached pipelines - {error.Message}");
            _device = null;
            device.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            _device = CreateDevice(window);
        }
    }

    internal async Task ShowAsync(MapRenderScene scene, RenderCamera initialCamera,
        Func<string, Task> copyTextAsync, CancellationToken cancellationToken)
    {
        if (_device is not { } device || _window is not { } window)
            throw new InvalidOperationException("The preview window has not been prepared.");

        window.Title = $"Live Preview - {scene.Name} - WebGPU - {device.Gpu.Description}";
        _renderer = await Task.Run(() => device.CreateRenderer(scene, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        LoadMemoryReclaimer.ReclaimIfNeeded(checkLargeObjectHeap: false);
        ReportFxDiagnostics();
        _interaction = new NativeMapRenderInteraction(scene, initialCamera, copyTextAsync);
        _interaction.Initialize(window);
        window.IsVisible = true;
        window.Focus();
        _timer.Start();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_window is not { } window || _disposed)
            return;

        try
        {
            // Avalonia already dispatches Cocoa events. Polling again can run Quit
            // inside Silk's event loop, where the window cannot be reset.
            if (!OperatingSystem.IsMacOS())
                window.DoEvents();
            if (_closeRequested || window.IsClosing)
            {
                Dispose();
                return;
            }

            window.DoUpdate();
            if (_closeRequested || window.IsClosing)
            {
                Dispose();
                return;
            }

            window.DoRender();
        }
        catch (Exception exception)
        {
            Exception failure = DisposeAfterFailure(exception) ?? exception;
            Failed?.Invoke(this, failure);
        }
    }

    private AggregateException? DisposeAfterFailure(Exception failure)
    {
        try
        {
            Dispose();
            return null;
        }
        catch (Exception cleanupFailure)
        {
            return new AggregateException(
                "Live Preview failed and its window could not be released cleanly.",
                failure,
                cleanupFailure);
        }
    }

    private LivePreviewDevice CreateDevice(IWindow window)
    {
        INativeWindow native = window.Native ??
            throw new PlatformNotSupportedException("Silk.NET did not expose a native surface for WebGPU.");
        nint metalLayer = 0;
        if (OperatingSystem.IsMacOS())
        {
            _layer ??= new CocoaMetalLayerHost(native.Cocoa ?? 0,
                Math.Max(1, window.FramebufferSize.X), Math.Max(1, window.FramebufferSize.Y));
            metalLayer = _layer.Layer;
        }
        ResizeRendererSurfaces(window);
        return _devices.Rent(native, metalLayer, _sourcePath);
    }

    private void Window_Resize(Vector2D<int> size)
    {
        if (_window is { } window)
            ResizeRendererSurfaces(window);
    }

    private void ResizeRendererSurfaces(IWindow window)
    {
        Vector2D<int> size = window.Size;
        Vector2D<int> framebuffer = window.FramebufferSize;
        _extents = new MapRenderSurfaceExtents(
            new MapRenderPixelExtent(Math.Max(1, size.X), Math.Max(1, size.Y)),
            new MapRenderPixelExtent(Math.Max(1, framebuffer.X), Math.Max(1, framebuffer.Y)));
        if (OperatingSystem.IsMacOS())
            _layer?.Resize(_extents.HostFramebuffer.Width, _extents.HostFramebuffer.Height);
    }

    private void Window_Update(double elapsedSeconds)
    {
        if (_window is { } window && _interaction?.Update(window, elapsedSeconds) == true)
            _closeRequested = true;
    }

    private void Window_Render(double elapsedSeconds)
    {
        if (_window is not { } window || window.FramebufferSize.X <= 0 || window.FramebufferSize.Y <= 0)
            return;
        if (_interaction is null || _renderer is null || !_renderer.Render(_interaction.Camera, _extents, _interaction.ShowPerformance))
            return;

        _performance.Update(_renderer, _extents, _interaction.ShowPerformance);
        ReportFxDiagnostics();
    }

    private void ReportFxDiagnostics()
    {
        if (_renderer is null || _fxDiagnostic is null) return;
        IReadOnlyList<string> diagnostics = _renderer.FxDiagnostics;
        while (_reportedFxDiagnostics < diagnostics.Count)
            _fxDiagnostic(diagnostics[_reportedFxDiagnostics++]);
    }

    private void Window_Closing() => _closeRequested = true;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        IWindow? window = _window;
        _window = null;
        if (window is not null)
        {
            window.Resize -= Window_Resize;
            window.FramebufferResize -= Window_Resize;
            window.Update -= Window_Update;
            window.Render -= Window_Render;
            window.Closing -= Window_Closing;
        }

        try
        {
            DisposeWindow(window);
        }
        finally
        {
            Stopped?.Invoke(this, EventArgs.Empty);
        }
    }

    private static IWindow CreateWindow()
    {
        WindowOptions options = WindowOptions.Default;
        options.Title = "Live Preview - IW4 Studio";
        options.Size = new Vector2D<int>(1280, 720);
        options.IsVisible = false;
        options.API = GraphicsAPI.None;
        options.VSync = false;
        options.ShouldSwapAutomatically = false;
        if (!OperatingSystem.IsMacOS())
            return Window.Create(options);

        // GLFW replaces the process-wide delegate on first use. Avalonia needs
        // its delegate for quit requests and to release its native callbacks.
        nint appDelegate = CocoaMetalLayerNative.ApplicationDelegate;
        CocoaMetalLayerNative.Retain(appDelegate);
        try
        {
            return Window.Create(options);
        }
        finally
        {
            if (CocoaMetalLayerNative.ApplicationDelegate != appDelegate)
                CocoaMetalLayerNative.ApplicationDelegate = appDelegate;
            CocoaMetalLayerNative.Release(appDelegate);
        }
    }

    private void DisposeWindow(IWindow? window)
    {
        try
        {
            _renderer?.Dispose();
            if (_device is { } device)
            {
                if (_closeRequested && _renderer is not null)
                    _devices.Return(device);
                else
                    device.Dispose();
            }
        }
        finally
        {
            if (OperatingSystem.IsMacOS())
                _layer?.Dispose();
            _interaction?.Dispose();
            window?.Reset();
        }
    }
}
