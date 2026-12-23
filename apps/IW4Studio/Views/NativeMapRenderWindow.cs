using System.Diagnostics;
using Avalonia.Threading;
using IW4.Render;
using IW4.Render.Resources;
using IW4.Studio.Desktop.Rendering;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>Owns the Silk window's event loop and Avalonia dispatcher lifetime.</summary>
internal abstract class NativeMapRenderWindow : IDisposable
{
    // A fixed delay is paid on top of rendering and caps the frame rate.
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.Zero
    };
    private readonly Action<string>? _trace;
    private IWindow? _window;
    private bool _closeRequested;
    private bool _disposed;

    protected NativeMapRenderWindow(
        MapRenderScene scene,
        RenderSceneSnapshot sceneSnapshot,
        string? mapEntityString,
        Func<string, Task>? copyTextAsync,
        Action<string>? trace = null)
    {
        Scene = scene ?? throw new ArgumentNullException(nameof(scene));
        SceneSnapshot = sceneSnapshot ?? throw new ArgumentNullException(nameof(sceneSnapshot));
        Interaction = new NativeMapRenderInteraction(
            scene,
            NativeMapRenderCamera.CreateInitial(scene.CameraBounds, mapEntityString),
            copyTextAsync);
        _trace = trace;
        _timer.Tick += Timer_Tick;
    }

    protected MapRenderScene Scene { get; }
    protected RenderSceneSnapshot SceneSnapshot { get; }
    protected NativeMapRenderInteraction Interaction { get; }
    protected RenderBuildMemoryReclaimer Startup { get; } = new();

    public event EventHandler<Exception>? Failed;
    public event EventHandler? Stopped;

    public void Show()
    {
        if (_disposed)
            throw new ObjectDisposedException(GetType().Name);
        if (_window is not null)
            return;

        IWindow window = CreateWindow();
        _window = window;
        window.Load += Window_Load;
        window.Resize += Window_Resize;
        window.FramebufferResize += Window_Resize;
        window.Update += Window_Update;
        window.Render += Window_Render;
        window.Closing += Window_Closing;
        try
        {
            _trace?.Invoke("native window initialization started");
            window.Initialize();
            _trace?.Invoke("native window initialization completed");
            _timer.Start();
            _trace?.Invoke("render timer started");
        }
        catch (Exception exception)
        {
            _trace?.Invoke($"native window initialization failed: {exception}");
            Dispose();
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

            PresentFrame(window);
        }
        catch (Exception exception)
        {
            _trace?.Invoke($"render loop failed: {exception}");
            try
            {
                Failed?.Invoke(this, exception);
            }
            finally
            {
                Dispose();
            }
        }
    }

    protected void ReclaimAfterFrame(bool settled)
    {
        if (!Startup.ShouldReclaimAfterFrame(settled))
            return;

        long start = Stopwatch.GetTimestamp();
        _trace?.Invoke("settled-startup memory reclaim started");
        bool reclaimed = RenderBuildMemoryReclaimer.TryReclaimSettledBuildWorkspace();
        _trace?.Invoke($"settled-startup memory reclaim completed; performed={reclaimed}; " +
            $"elapsed={Stopwatch.GetElapsedTime(start).TotalMilliseconds:0}ms");
    }

    private void Window_Load()
    {
        if (_window is { } window)
            Load(window);
    }

    private void Window_Resize(Vector2D<int> size)
    {
        if (_window is { } window)
            ResizeRendererSurfaces(window);
    }

    protected void ResizeRendererSurfaces(IWindow window)
    {
        Vector2D<int> size = window.Size;
        Vector2D<int> framebuffer = window.FramebufferSize;
        Resize(new MapRenderSurfaceExtents(
            new MapRenderPixelExtent(Math.Max(1, size.X), Math.Max(1, size.Y)),
            new MapRenderPixelExtent(Math.Max(1, framebuffer.X), Math.Max(1, framebuffer.Y))));
    }

    private void Window_Update(double elapsedSeconds)
    {
        if (_window is { } window && Interaction.Update(window, elapsedSeconds))
            _closeRequested = true;
    }

    private void Window_Render(double elapsedSeconds)
    {
        if (_window is { } window)
            Render(window);
    }

    private void Window_Closing() => _closeRequested = true;

    public void Dispose()
    {
        if (_disposed)
            return;

        _trace?.Invoke("Live Preview host disposal started");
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
            _trace?.Invoke("Live Preview host disposal completed");
            Stopped?.Invoke(this, EventArgs.Empty);
        }
    }

    protected abstract IWindow CreateWindow();
    protected abstract void Load(IWindow window);
    protected abstract void Resize(MapRenderSurfaceExtents extents);
    protected abstract void PresentFrame(IWindow window);
    protected abstract void Render(IWindow window);
    protected abstract void DisposeWindow(IWindow? window);
}
