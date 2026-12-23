using System.Runtime.Versioning;
using IW4.Render;
using IW4.Render.Metal;
using IW4.Render.Metal.Native;
using IW4.Render.Resources;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Native Silk.NET host for the macOS Metal map renderer. Metal owns command
/// submission and drawable presentation; the Silk window supplies only the
/// Cocoa window, event pump, and input devices.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class SilkMetalMapRenderWindow : NativeMapRenderWindow
{
    private MetalLayerHost? _layerHost;
    private MetalMapRenderer? _renderer;

    internal SilkMetalMapRenderWindow(
        MapRenderScene scene,
        RenderSceneSnapshot sceneSnapshot,
        string? mapEntityString,
        Func<string, Task>? copyTextAsync)
        : base(scene, sceneSnapshot, mapEntityString, copyTextAsync)
    {
    }

    protected override IWindow CreateWindow()
    {
        WindowOptions options = WindowOptions.Default;
        options.Title = $"Live Preview - {Scene.Name} - IW4 Studio";
        options.Size = new Vector2D<int>(1280, 720);
        options.API = GraphicsAPI.None;
        options.VSync = false;
        options.ShouldSwapAutomatically = false;

        return Window.Create(options);
    }

    protected override void PresentFrame(IWindow window)
    {
        window.DoRender();
        _renderer?.RecordPresentedFrame();
        if (Startup.IsPending && _renderer is { } renderer)
            ReclaimAfterFrame(renderer.IsStartupWorkingSetSettled(Interaction.Camera));
    }

    protected override void Load(IWindow window)
    {
        nint cocoaWindow = window.Native?.Cocoa ?? 0;
        if (cocoaWindow == 0)
        {
            throw new InvalidOperationException(
                "Silk.NET did not expose the native Cocoa window required " +
                "by the Metal renderer.");
        }

        Vector2D<int> framebufferSize = window.FramebufferSize;
        _layerHost = new MetalLayerHost(
            cocoaWindow,
            Math.Max(1, framebufferSize.X),
            Math.Max(1, framebufferSize.Y));
        _renderer = new MetalMapRenderer(_layerHost)
        {
            EditorPreviewFogRenderingEnabled = true,
            ShowTexturedGeometry = true
        };
        // Establish the logical Scene and physical drawable extents before
        // scene resources are created. Retina hosts otherwise build a full
        // physical-size scene target only to replace it immediately after
        // Load.
        ResizeRendererSurfaces(window);
        Vector2D<int> initialSize = window.Size;
        _renderer.Load(
            Scene,
            SceneSnapshot,
            Interaction.Camera,
            Math.Max(1, initialSize.X) /
            (float)Math.Max(1, initialSize.Y));
        Interaction.Initialize(window);
    }

    protected override void Resize(MapRenderSurfaceExtents extents)
    {
        if (_layerHost is not { } layerHost)
            return;

        layerHost.Resize(extents.HostFramebuffer.Width, extents.HostFramebuffer.Height);
        _renderer?.Resize(extents);
    }

    protected override void Render(IWindow window) =>
        _renderer?.Render(Interaction.Camera);

    protected override void DisposeWindow(IWindow? window)
    {
        try
        {
            try
            {
                _renderer?.Dispose();
            }
            finally
            {
                _renderer = null;
                try
                {
                    _layerHost?.Dispose();
                }
                finally
                {
                    _layerHost = null;
                    Interaction.Dispose();
                }
            }
        }
        finally
        {
            window?.Reset();
        }
    }
}
