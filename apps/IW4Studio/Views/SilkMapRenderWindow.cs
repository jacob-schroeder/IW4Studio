using System.Diagnostics;
using IW4.Render;
using IW4.Render.Diagnostics;
using IW4.Render.OpenGl;
using IW4.Render.Resources;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Native Silk.NET host for a full-map OpenGL render. It deliberately owns
/// its own framebuffer and context; the map renderer's presentation path
/// targets a native Silk back buffer rather than an Avalonia composition FBO.
/// </summary>
internal sealed class SilkMapRenderWindow : NativeMapRenderWindow
{
    private static readonly long TelemetryRefreshTicks =
        Math.Max(1, Stopwatch.Frequency);
    private const double FrameTimingAverageWeight = 1.0 / 32.0;

    private SilkMapRenderOpenGlShareGroup.Lease? _shareGroupLease;
    private SilkOpenGlMapRenderer? _renderer;
    private SilkMapRenderFpsOverlay? _fpsOverlay;
    private MapRenderFrameTelemetrySnapshot? _telemetrySnapshot;
    private long _nextTelemetryRefreshTimestamp;
    private double _hostRenderMilliseconds;
    private double _hostRenderAverageMilliseconds;
    private double _swapMilliseconds;
    private double _swapAverageMilliseconds;
    private bool _hasTimingSample;

    internal SilkMapRenderWindow(
        MapRenderScene scene,
        RenderSceneSnapshot sceneSnapshot,
        string? mapEntityString,
        Func<string, Task>? copyTextAsync)
        : base(scene, sceneSnapshot, mapEntityString, copyTextAsync,
            message => LivePreviewDebugDump.Write($"OpenGL {message}"))
    {
    }

    protected override IWindow CreateWindow()
    {
        LivePreviewDebugDump.Write(
            $"OpenGL Live Preview host Show started; scene={Scene.Name}");

        WindowOptions options = SilkMapRenderOpenGlShareGroup.CreateWindowOptions();
        options.Title = $"Live Preview - {Scene.Name} - IW4 Studio";
        options.Size = new Vector2D<int>(1280, 720);

        LivePreviewDebugDump.Write(
            "OpenGL share-group acquisition started");
        _shareGroupLease = SilkMapRenderOpenGlShareGroup.Acquire();
        LivePreviewDebugDump.Write(
            "OpenGL share-group acquisition completed");
        options.SharedContext = _shareGroupLease.SharedContext;
        try
        {
            LivePreviewDebugDump.Write(
                "OpenGL native window creation started");
            IWindow window = Window.Create(options);
            LivePreviewDebugDump.Write(
                "OpenGL native window creation completed");
            return window;
        }
        catch (Exception exception)
        {
            LivePreviewDebugDump.Write(
                $"OpenGL native window creation failed: {exception}");
            _shareGroupLease.Dispose();
            _shareGroupLease = null;
            throw;
        }
    }

    protected override void PresentFrame(IWindow window)
    {
        bool firstFrame = Startup.IsFirstFrame;
        if (firstFrame)
        {
            LivePreviewDebugDump.Write(
                "OpenGL first frame render started");
        }
        long renderStartTimestamp = Stopwatch.GetTimestamp();
        window.DoRender();
        long swapStartTimestamp = Stopwatch.GetTimestamp();
        if (window.GLContext is not { } context)
        {
            throw new InvalidOperationException(
                "The initialized Live Preview window has no OpenGL context.");
        }
        context.SwapBuffers();
        long renderEndTimestamp = Stopwatch.GetTimestamp();
        _swapMilliseconds =
            (renderEndTimestamp - swapStartTimestamp) * 1000.0 /
            Stopwatch.Frequency;
        _hostRenderMilliseconds =
            (renderEndTimestamp - renderStartTimestamp) * 1000.0 /
            Stopwatch.Frequency;
        _swapAverageMilliseconds = UpdateAverage(_swapAverageMilliseconds, _swapMilliseconds);
        _hostRenderAverageMilliseconds = UpdateAverage(_hostRenderAverageMilliseconds, _hostRenderMilliseconds);
        _hasTimingSample = true;

        _renderer?.RecordPresentedFrame();
        if (firstFrame)
        {
            LivePreviewDebugDump.Write(
                $"OpenGL first frame presented; " +
                $"renderAndSwap={Stopwatch.GetElapsedTime(renderStartTimestamp, renderEndTimestamp).TotalMilliseconds:0}ms; " +
                $"swap={Stopwatch.GetElapsedTime(swapStartTimestamp, renderEndTimestamp).TotalMilliseconds:0}ms");
        }
        if (Startup.IsPending && _renderer is { } renderer)
            ReclaimAfterFrame(renderer.IsStartupWorkingSetSettled(Interaction.Camera));
        RefreshTelemetrySnapshot(renderEndTimestamp);
    }

    private double UpdateAverage(double average, double sample) =>
        _hasTimingSample ? average + (sample - average) * FrameTimingAverageWeight : sample;

    private void RefreshTelemetrySnapshot(long timestamp)
    {
        if (_renderer is not { } renderer ||
            (_telemetrySnapshot is not null &&
             timestamp < _nextTelemetryRefreshTimestamp))
        {
            return;
        }

        _telemetrySnapshot = renderer.FrameTelemetry;
        _nextTelemetryRefreshTimestamp = timestamp + TelemetryRefreshTicks;
    }

    protected override void Load(IWindow window)
    {
        LivePreviewDebugDump.Write(
            "OpenGL Window_Load entered");
        SilkMapRenderOpenGlShareGroup.Lease shareGroupLease =
            _shareGroupLease ?? throw new InvalidOperationException(
                "The Silk map render window has no OpenGL share-group lease.");
        GL gl = GL.GetApi(window);
        LivePreviewDebugDump.Write(
            $"OpenGL context: {DescribeOpenGlContext(gl)}");
        long successfulLinksBefore =
            shareGroupLease.ProgramCache.SuccessfulLinkCount;
        long linkReusesBefore =
            shareGroupLease.ProgramCache.LinkReuseCount;
        long binaryHitsBefore =
            shareGroupLease.ProgramCache.ProgramBinaryLoadHitCount;
        long binaryStoresBefore =
            shareGroupLease.ProgramCache.ProgramBinaryStoreCount;
        LivePreviewDebugDump.Write(
            "OpenGL map renderer construction started");
        _renderer = new SilkOpenGlMapRenderer(
            gl,
            shareGroupLease.ProgramCache);
        _renderer.EditorPreviewFogRenderingEnabled = true;
        _renderer.ShowTexturedGeometry = true;
        _renderer.SetHostFramebuffer(0);
        LivePreviewDebugDump.Write(
            "OpenGL map renderer construction completed");
        Vector2D<int> initialSize = window.Size;
        float initialAspectRatio =
            Math.Max(1, initialSize.X) /
            (float)Math.Max(1, initialSize.Y);
        long rendererLoadStarted = Stopwatch.GetTimestamp();
        LivePreviewDebugDump.Write(
            $"OpenGL map renderer Load started; " +
            $"window={initialSize.X}x{initialSize.Y}; " +
            $"framebuffer={window.FramebufferSize.X}x{window.FramebufferSize.Y}");
        _renderer.Load(
            Scene,
            SceneSnapshot,
            Interaction.Camera,
            initialAspectRatio,
            LivePreviewDebugDump.IsEnabled
                ? LivePreviewDebugDump.Write
                : null);
        LivePreviewDebugDump.Write(
            $"OpenGL map renderer Load completed; " +
            $"elapsed={Stopwatch.GetElapsedTime(rendererLoadStarted).TotalMilliseconds:0}ms");
        string programReuse =
            $"OpenGL program reuse for '{Scene.Name}': " +
            $"newLinks={shareGroupLease.ProgramCache.SuccessfulLinkCount - successfulLinksBefore}, " +
            $"binaryHits={shareGroupLease.ProgramCache.ProgramBinaryLoadHitCount - binaryHitsBefore}, " +
            $"binaryStores={shareGroupLease.ProgramCache.ProgramBinaryStoreCount - binaryStoresBefore}, " +
            $"reusedLinks={shareGroupLease.ProgramCache.LinkReuseCount - linkReusesBefore}, " +
            $"cached={shareGroupLease.ProgramCache.CachedProgramCount}/" +
            $"{shareGroupLease.ProgramCache.MaximumEntryCount}, " +
            $"capacityBypass={shareGroupLease.ProgramCache.CapacityBypassCount}.";
        Console.WriteLine(programReuse);
        LivePreviewDebugDump.Write(programReuse);
        LivePreviewDebugDump.Write(
            "OpenGL FPS overlay construction started");
        _fpsOverlay = new SilkMapRenderFpsOverlay(gl);
        LivePreviewDebugDump.Write(
            "OpenGL FPS overlay construction completed");
        LivePreviewDebugDump.Write(
            "OpenGL initial surface resize started");
        ResizeRendererSurfaces(window);
        LivePreviewDebugDump.Write(
            "OpenGL initial surface resize completed");
        LivePreviewDebugDump.Write(
            "OpenGL interaction initialization started");
        Interaction.Initialize(window);
        LivePreviewDebugDump.Write(
            "OpenGL interaction initialization completed");
        LivePreviewDebugDump.Write(
            "OpenGL Window_Load completed");
    }

    private static string DescribeOpenGlContext(GL gl)
    {
        try
        {
            return
                $"vendor={gl.GetStringS(StringName.Vendor)}; " +
                $"renderer={gl.GetStringS(StringName.Renderer)}; " +
                $"version={gl.GetStringS(StringName.Version)}; " +
                $"glsl={gl.GetStringS(StringName.ShadingLanguageVersion)}";
        }
        catch (Exception exception)
        {
            return $"identity unavailable ({exception.Message})";
        }
    }

    protected override void Resize(MapRenderSurfaceExtents extents)
    {
        if (_renderer is not { } renderer)
            return;

        renderer.SetHostFramebuffer(0);
        renderer.Resize(extents);
    }

    protected override void Render(IWindow window)
    {
        SilkOpenGlMapRenderer? renderer = _renderer;
        renderer?.Render(Interaction.Camera);
        if (renderer is null || _fpsOverlay is not { } fpsOverlay ||
            _telemetrySnapshot is not { } telemetrySnapshot)
        {
            return;
        }

        Vector2D<int> logicalSize = window.Size;
        Vector2D<int> framebufferSize = window.FramebufferSize;
        float renderScaling = Math.Max(
            framebufferSize.X / (float)Math.Max(1, logicalSize.X),
            framebufferSize.Y / (float)Math.Max(1, logicalSize.Y));
        try
        {
            fpsOverlay.Render(
                telemetrySnapshot,
                _hostRenderMilliseconds,
                _hostRenderAverageMilliseconds,
                _swapMilliseconds,
                _swapAverageMilliseconds,
                Math.Max(1, framebufferSize.X),
                Math.Max(1, framebufferSize.Y),
                renderScaling);
        }
        finally
        {
            // The HUD changes only program/VAO/buffer and fixed draw state.
            // Its texture bindings stay untouched, so retain the renderer's
            // known texture state instead of discarding it wholesale.
            renderer.AdoptStateAfterExternalOpenGlOverlay();
        }
    }

    protected override void DisposeWindow(IWindow? window)
    {
        try
        {
            if (window?.GLContext is { } context &&
                !context.IsCurrent)
            {
                context.MakeCurrent();
            }
            try
            {
                _fpsOverlay?.Dispose();
            }
            finally
            {
                _fpsOverlay = null;
                _telemetrySnapshot = null;
                try
                {
                    _renderer?.Dispose();
                }
                finally
                {
                    _renderer = null;
                    Interaction.Dispose();
                }
            }
        }
        finally
        {
            window?.Reset();
            _shareGroupLease?.Dispose();
            _shareGroupLease = null;
        }
    }
}
