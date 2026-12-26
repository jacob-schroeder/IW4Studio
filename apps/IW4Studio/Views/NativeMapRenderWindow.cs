using Avalonia.Threading;
using IW4.Render;
using IW4.Render.Navigation;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Editors.Sound;
using IW4.Studio.Desktop.Lifecycle;
using IW4.Studio.Desktop.Rendering;
using IW4.Studio.Desktop.Rendering.Audio;
using IW4.Studio.Desktop.Rendering.WalkWeapons;
using IW4.Studio.Documents;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>Owns the Silk window's event loop and Avalonia dispatcher lifetime.</summary>
internal sealed class NativeMapRenderWindow : IDisposable
{
    // A zero interval immediately requeues the tick, even at Input priority.
    // Yield to Cocoa between frames or mouse deltas arrive in ~50 ms batches.
    private readonly DispatcherTimer _timer = new(
        OperatingSystem.IsMacOS() ? DispatcherPriority.Input : DispatcherPriority.Render)
    {
        Interval = OperatingSystem.IsMacOS() ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero
    };
    private readonly LivePreviewDeviceCache _devices;
    private readonly FastFileWorkspace _workspace;
    private WalkWeaponPickerWindow? _weaponPicker;
    private NativeMapRenderInteraction? _interaction;
    private readonly NativeMapPerformance _performance = new();
    private readonly Action<string>? _previewDiagnostic;
    private CocoaMetalLayerHost? _layer;
    private LivePreviewDevice? _device;
    private WebGpuMapRenderer? _renderer;
    private LivePreviewAudio? _audio;
    private int _reportedFxDiagnostics;
    private MapRenderSurfaceExtents _extents;
    private IWindow? _window;
    private bool _closeRequested;
    private bool _disposed;

    internal NativeMapRenderWindow(
        LivePreviewDeviceCache devices,
        FastFileWorkspace workspace,
        Action<string>? previewDiagnostic)
    {
        _previewDiagnostic = previewDiagnostic;
        _devices = devices;
        _workspace = workspace;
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
        IReadOnlyList<RenderCamera> playerStarts, Func<string, Task> copyTextAsync, CancellationToken cancellationToken)
    {
        if (_device is not { } device || _window is not { } window)
            throw new InvalidOperationException("The preview window has not been prepared.");

        window.Title = $"Live Preview - {scene.Name}";
        _renderer = await Task.Run(() => device.CreateRenderer(scene, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        LoadMemoryReclaimer.ReclaimIfNeeded(checkLargeObjectHeap: false);
        ReportFxDiagnostics();
        _interaction = new NativeMapRenderInteraction(scene, initialCamera, playerStarts, copyTextAsync);
        _interaction.Initialize(window);
        if (!_workspace.IsBlank && SoundPreviewPlayer.IsPlatformSupported)
            _audio = new LivePreviewAudio(scene, _workspace, _previewDiagnostic);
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
        return _devices.Rent(native, metalLayer, _workspace.SourcePath);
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
        if (_interaction?.Update(elapsedSeconds) == true)
            _closeRequested = true;
        else if (_weaponPicker is null && _interaction is { ChoosingWeapon: true } interaction && _renderer is { } renderer)
            ShowWeaponPicker(interaction, renderer);
        _audio?.SetSuspended(_interaction?.SuspendAudio != false);
        _audio?.TrackPlayer(_interaction?.Movement, _interaction?.VisibleWeapon?.Sounds);
    }

    private void ShowWeaponPicker(NativeMapRenderInteraction interaction, WebGpuMapRenderer renderer)
    {
        var picker = new WalkWeaponPickerWindow(WalkWeaponAssets.List(_workspace), interaction.WeaponName, EquipAsync);
        _weaponPicker = picker;
        picker.Closed += (_, _) =>
        {
            _weaponPicker = null;
            if (!_disposed && !_closeRequested)
                interaction.ResumeWalk();
        };
        picker.Show();

        async Task EquipAsync(string? name, CancellationToken cancellationToken)
        {
            WalkWeapon? weapon = name is null ? null : await Task.Run(
                () => WalkWeaponAssets.Load(_workspace, name, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            renderer.Equip(weapon);
            interaction.Equip(name, weapon);
        }
    }

    private void Window_Render(double elapsedSeconds)
    {
        if (_window is not { } window || window.FramebufferSize.X <= 0 || window.FramebufferSize.Y <= 0)
            return;
        if (_interaction is null || _renderer is null ||
            !_renderer.Render(_interaction.Camera, _extents, _interaction.ShowPerformance, _interaction.VisibleWeapon))
            return;

        _audio?.Update(_interaction.Camera, _renderer.ElapsedMilliseconds, _interaction.VisibleWeapon?.Effects);
        _performance.Update(_renderer, _extents, _interaction);
        ReportFxDiagnostics();
    }

    private void ReportFxDiagnostics()
    {
        if (_renderer is null || _previewDiagnostic is null) return;
        IReadOnlyList<string> diagnostics = _renderer.FxDiagnostics;
        while (_reportedFxDiagnostics < diagnostics.Count)
            _previewDiagnostic(diagnostics[_reportedFxDiagnostics++]);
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
            _audio?.Dispose();
            _weaponPicker?.Close();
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
