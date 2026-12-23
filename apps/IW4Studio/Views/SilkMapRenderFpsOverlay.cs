using System.Runtime.InteropServices;
using System.Text;
using IW4.Render.Diagnostics;
using IW4.Render.OpenGl.Programs;
using Silk.NET.OpenGL;
using static IW4.Render.Diagnostics.MapRenderTelemetryOverlayText;

namespace IW4.Studio.Desktop.Views;

/// <summary>
/// Compact, self-contained renderer telemetry HUD drawn after presentation.
/// It intentionally uses a pixel font so the native Silk window needs no
/// additional UI or font-rendering dependency.
/// </summary>
internal sealed unsafe class SilkMapRenderFpsOverlay : IDisposable
{
    private readonly GL _gl;
    private readonly uint _program;
    private readonly uint _vertexArray;
    private readonly uint _vertexBuffer;
    private readonly int _framebufferSizeLocation;
    private readonly int _colorLocation;
    private readonly List<float> _geometryVertices = [];
    private int _glyphPixelSize;
    private int _framebufferWidth;
    private MapRenderFrameTelemetrySnapshot? _displayedTelemetry;
    private string? _displayedText;
    private int _backgroundVertexCount;
    private int _textVertexCount;
    private bool _disposed;

    public SilkMapRenderFpsOverlay(GL gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _program = OpenGlProgramLinker.Link(
            _gl, VertexShaderSource, FragmentShaderSource, "OpenGL telemetry overlay");
        _framebufferSizeLocation = _gl.GetUniformLocation(
            _program,
            "uFramebufferSize");
        _colorLocation = _gl.GetUniformLocation(_program, "uColor");
        _vertexArray = _gl.GenVertexArray();
        _vertexBuffer = _gl.GenBuffer();
        if (_vertexArray == 0 || _vertexBuffer == 0)
        {
            Dispose();
            throw new InvalidOperationException(
                "OpenGL did not allocate the telemetry overlay resources.");
        }

        _gl.BindVertexArray(_vertexArray);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vertexBuffer);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(
            0,
            2,
            VertexAttribPointerType.Float,
            normalized: false,
            2 * sizeof(float),
            (void*)0);
        _gl.BindVertexArray(0);
    }

    /// <summary>
    /// Draws the cached renderer snapshot in the upper-left of the current
    /// native window back buffer. A snapshot identity change occurs only at
    /// the host's low-frequency refresh, keeping ordinary frames allocation
    /// and buffer-upload free.
    /// </summary>
    public void Render(
        MapRenderFrameTelemetrySnapshot telemetry,
        double hostRenderMilliseconds,
        double hostRenderAverageMilliseconds,
        double swapMilliseconds,
        double swapAverageMilliseconds,
        int framebufferWidth,
        int framebufferHeight,
        float renderScaling)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(telemetry);
        if (framebufferWidth <= 0 || framebufferHeight <= 0)
            return;

        int glyphPixelSize =
            MapRenderTelemetryOverlayGeometry.GetGlyphPixelSize(
                renderScaling,
                framebufferWidth);
        bool scaleChanged = glyphPixelSize != _glyphPixelSize;
        bool widthChanged = framebufferWidth != _framebufferWidth;
        if (!ReferenceEquals(telemetry, _displayedTelemetry))
        {
            string text = BuildText(
                telemetry,
                hostRenderMilliseconds,
                hostRenderAverageMilliseconds,
                swapMilliseconds,
                swapAverageMilliseconds);
            if (scaleChanged || widthChanged ||
                !string.Equals(text, _displayedText, StringComparison.Ordinal))
            {
                UploadGeometry(text, glyphPixelSize, framebufferWidth);
            }

            _displayedTelemetry = telemetry;
            _displayedText = text;
        }
        else if ((scaleChanged || widthChanged) &&
                 _displayedText is { } displayedText)
            UploadGeometry(displayedText, glyphPixelSize, framebufferWidth);

        if (_textVertexCount == 0)
            return;

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.DrawBuffer(DrawBufferMode.Back);
        _gl.Viewport(
            0,
            0,
            checked((uint)framebufferWidth),
            checked((uint)framebufferHeight));
        _gl.Disable(EnableCap.ScissorTest);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.StencilTest);
        _gl.Disable(EnableCap.CullFace);
        _gl.Disable(EnableCap.FramebufferSrgb);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendEquationSeparate(
            BlendEquationModeEXT.FuncAdd,
            BlendEquationModeEXT.FuncAdd);
        _gl.BlendFuncSeparate(
            BlendingFactor.SrcAlpha,
            BlendingFactor.OneMinusSrcAlpha,
            BlendingFactor.One,
            BlendingFactor.OneMinusSrcAlpha);
        _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        _gl.ColorMask(true, true, true, true);
        _gl.UseProgram(_program);
        _gl.Uniform2(
            _framebufferSizeLocation,
            (float)framebufferWidth,
            (float)framebufferHeight);
        _gl.BindVertexArray(_vertexArray);

        _gl.Uniform4(_colorLocation, 0f, 0f, 0f, 0.65f);
        _gl.DrawArrays(
            PrimitiveType.Triangles,
            0,
            checked((uint)_backgroundVertexCount));
        _gl.Uniform4(_colorLocation, 0.93f, 0.97f, 1f, 1f);
        _gl.DrawArrays(
            PrimitiveType.Triangles,
            _backgroundVertexCount,
            checked((uint)_textVertexCount));

        // Match the renderer's post-presentation handoff for every binding
        // the HUD changes. Fixed pipeline state is deliberately re-applied by
        // the renderer on its next authored pass.
        _gl.BindVertexArray(0);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);
        _gl.UseProgram(0);
    }

    private static string BuildText(
        MapRenderFrameTelemetrySnapshot telemetry,
        double hostRenderMilliseconds,
        double hostRenderAverageMilliseconds,
        double swapMilliseconds,
        double swapAverageMilliseconds)
    {
        var text = new StringBuilder(769);
        text.AppendLine("OPENGL");
        text.Append("FPS ");
        AppendOneDecimal(text, telemetry.PresentedFramesPerSecond);
        text.Append("  PRESENT ");
        AppendOneDecimal(text, telemetry.PresentedFrameMilliseconds.Latest);
        text.Append(" MS  HOST ");
        AppendOneDecimal(text, hostRenderMilliseconds);
        text.Append(" / AVG ");
        AppendOneDecimal(text, hostRenderAverageMilliseconds);
        text.Append(" MS  SWAP ");
        AppendOneDecimal(text, swapMilliseconds);
        text.Append(" / AVG ");
        AppendOneDecimal(text, swapAverageMilliseconds);
        text.AppendLine(" MS");

        AppendCpuAndGpuTiming(text, telemetry);

        AppendCounter(text, telemetry, "DRAW ", MapRenderFrameCounter.DrawCalls);
        AppendCounter(text, telemetry, "  LOGICAL ", MapRenderFrameCounter.LogicalDrawCommands);
        AppendCounter(text, telemetry, "  MDRAW ", MapRenderFrameCounter.MultiDrawApiCalls);
        AppendCounter(text, telemetry, " / ", MapRenderFrameCounter.MultiDrawCommands);
        AppendCounter(text, telemetry, "  TRI ", MapRenderFrameCounter.Triangles);
        text.AppendLine();

        AppendCounter(text, telemetry, "GL TRACKED ", MapRenderFrameCounter.OpenGlCalls);
        AppendCounter(text, telemetry, "  ELIDED ", MapRenderFrameCounter.StateShadowElidedCalls);
        AppendCounter(text, telemetry, "  PROG ", MapRenderFrameCounter.ProgramChanges);
        AppendCounter(text, telemetry, "  VAO ", MapRenderFrameCounter.VertexArrayChanges);
        AppendCounter(text, telemetry, "  TEX ", MapRenderFrameCounter.TextureChanges);
        AppendCounter(text, telemetry, "  STATE ", MapRenderFrameCounter.RenderStateChanges);
        AppendCounter(text, telemetry, "  UNIFORM ", MapRenderFrameCounter.UniformUpdates);
        text.AppendLine();

        AppendCounter(text, telemetry, "STATIC BUNDLE  BIND ", MapRenderFrameCounter.StaticExecutionBundleBinds);
        AppendCounter(text, telemetry, "  REUSE ", MapRenderFrameCounter.StaticExecutionBundleReuses);
        text.AppendLine();

        AppendResourceTelemetry(text, telemetry);
        return text.ToString();
    }

    private void UploadGeometry(
        string label,
        int glyphPixelSize,
        int framebufferWidth)
    {
        List<float> vertices = _geometryVertices;
        (_backgroundVertexCount, _textVertexCount) =
            MapRenderTelemetryOverlayGeometry.Write(
                MapRenderTelemetryOverlayGeometry.WrapText(
                    label,
                    framebufferWidth,
                    glyphPixelSize),
                glyphPixelSize,
                vertices);
        Span<float> values = CollectionsMarshal.AsSpan(vertices);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vertexBuffer);
        fixed (float* valuesPointer = values)
        {
            _gl.BufferData(
                BufferTargetARB.ArrayBuffer,
                checked((nuint)(values.Length * sizeof(float))),
                valuesPointer,
                BufferUsageARB.DynamicDraw);
        }

        _glyphPixelSize = glyphPixelSize;
        _framebufferWidth = framebufferWidth;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_vertexBuffer != 0)
            _gl.DeleteBuffer(_vertexBuffer);
        if (_vertexArray != 0)
            _gl.DeleteVertexArray(_vertexArray);
        if (_program != 0)
            _gl.DeleteProgram(_program);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(SilkMapRenderFpsOverlay));
    }

    private const string VertexShaderSource = """
        #version 330 core
        layout (location = 0) in vec2 aPosition;

        uniform vec2 uFramebufferSize;

        void main()
        {
            vec2 normalized = aPosition / uFramebufferSize;
            gl_Position = vec4(
                normalized.x * 2.0 - 1.0,
                1.0 - normalized.y * 2.0,
                0.0,
                1.0);
        }
        """;

    private const string FragmentShaderSource = """
        #version 330 core
        uniform vec4 uColor;
        out vec4 oColor;

        void main()
        {
            oColor = uColor;
        }
        """;
}
