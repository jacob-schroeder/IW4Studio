using Avalonia.Threading;
using IW4.Render;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Lifecycle;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>Owns the Silk window's event loop and Avalonia dispatcher lifetime.</summary>
internal sealed class NativeMapRenderWindow : IDisposable
{
    // A fixed delay is paid on top of rendering and caps the frame rate.
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.Zero
    };
    private readonly MapRenderScene _scene;
    private readonly NativeMapRenderInteraction _interaction;
    private int _framesUntilReclaim = 2;
    private readonly Action<string>? _fxDiagnostic;
    private CocoaMetalLayerHost? _layer;
    private GpuDevice? _gpu;
    private WebGpuMapRenderer? _renderer;
    private int _reportedFxDiagnostics;
    private MapRenderSurfaceExtents _extents;
    private IWindow? _window;
    private bool _closeRequested;
    private bool _disposed;

    internal NativeMapRenderWindow(
        MapRenderScene scene,
        RenderCamera initialCamera,
        Func<string, Task>? copyTextAsync,
        Action<string>? fxDiagnostic)
    {
        _fxDiagnostic = fxDiagnostic;
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _interaction = new NativeMapRenderInteraction(scene, initialCamera, copyTextAsync);
        _timer.Tick += Timer_Tick;
    }

    internal event EventHandler<Exception>? Failed;
    internal event EventHandler? Stopped;

    internal void Show()
    {
        if (_disposed)
            throw new ObjectDisposedException(GetType().Name);
        if (_window is not null)
            return;

        try
        {
            IWindow window = CreateWindow();
            _window = window;
            window.Load += Window_Load;
            window.Resize += Window_Resize;
            window.FramebufferResize += Window_Resize;
            window.Update += Window_Update;
            window.Render += Window_Render;
            window.Closing += Window_Closing;
            window.Initialize();
            _timer.Start();
        }
        catch (Exception exception)
        {
            if (DisposeAfterFailure(exception) is { } combinedFailure)
                throw combinedFailure;
            throw;
        }
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_window is not { } window || _disposed)
            return;

        try
        {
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

    private void Window_Load()
    {
        if (_window is not { } window) return;
        INativeWindow native = window.Native ??
            throw new PlatformNotSupportedException("Silk.NET did not expose a native surface for WebGPU.");
        nint metalLayer = 0;
        if (OperatingSystem.IsMacOS())
        {
            _layer = new CocoaMetalLayerHost(native.Cocoa ?? 0,
                Math.Max(1, window.FramebufferSize.X), Math.Max(1, window.FramebufferSize.Y));
            metalLayer = _layer.Layer;
        }
        _gpu = new GpuDevice(native, metalLayer);
        window.Title = $"Live Preview - {_scene.Name} - WebGPU - {_gpu.Description}";
        ResizeRendererSurfaces(window);
        _renderer = new WebGpuMapRenderer(_gpu, _scene);
        ReportFxDiagnostics();
        _interaction.Initialize(window);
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
        if (_window is { } window && _interaction.Update(window, elapsedSeconds))
            _closeRequested = true;
    }

    private void Window_Render(double elapsedSeconds)
    {
        if (_window is not { } window || window.FramebufferSize.X <= 0 || window.FramebufferSize.Y <= 0)
            return;
        if (_renderer?.Render(_interaction.Camera, _extents) != true)
            return;

        ReportFxDiagnostics();
        // Give the renderer one reclamation attempt after two successful presents.
        if (_framesUntilReclaim > 0 && --_framesUntilReclaim == 0)
            LoadMemoryReclaimer.ReclaimIfNeeded(checkLargeObjectHeap: false);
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
            window.Load -= Window_Load;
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

    private IWindow CreateWindow()
    {
        WindowOptions options = WindowOptions.Default;
        options.Title = $"Live Preview - {_scene.Name} - IW4 Studio";
        options.Size = new Vector2D<int>(1280, 720);
        options.API = GraphicsAPI.None;
        options.VSync = false;
        options.ShouldSwapAutomatically = false;
        return Window.Create(options);
    }

    private void DisposeWindow(IWindow? window)
    {
        try
        {
            _renderer?.Dispose();
            _gpu?.Dispose();
            if (OperatingSystem.IsMacOS())
                _layer?.Dispose();
        }
        finally
        {
            _interaction.Dispose();
            window?.Reset();
        }
    }
}
