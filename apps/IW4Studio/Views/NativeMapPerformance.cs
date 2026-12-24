using System.Diagnostics;
using System.Globalization;
using IW4.Render;
using IW4.Render.WebGpu.Maps;
using SkiaSharp;

namespace IW4.Studio.Desktop.Views;

internal sealed class NativeMapPerformance
{
    private Task<(MapRenderPixelExtent Size, byte[] Pixels)>? _drawing;
    private byte[] _pixels = [];
    private long _start;
    private int _frames;
    private int _gpuSamples;
    private double _cpuTime;
    private double _gpuTime;

    internal void Update(WebGpuMapRenderer renderer, MapRenderSurfaceExtents extents, bool visible)
    {
        if (!visible)
        {
            if (_start != 0)
            {
                _drawing = null;
                _pixels = [];
                Reset(0);
            }
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_start == 0)
        {
            Reset(now);
            return;
        }

        // Rasterizing the first label can load fonts. Only the upload belongs on
        // the render thread, and the worker exclusively owns the pixels until then.
        if (_drawing is { IsCompleted: true } drawing)
        {
            var (size, pixels) = drawing.GetAwaiter().GetResult();
            renderer.SetOverlay(size, pixels);
            _pixels = pixels;
            _drawing = null;
        }

        _frames++;
        _cpuTime += renderer.CpuMilliseconds;
        if (renderer.GpuMilliseconds is { } sample)
        {
            _gpuTime += sample;
            _gpuSamples++;
        }

        double seconds = Stopwatch.GetElapsedTime(_start, now).TotalSeconds;
        if (seconds < 0.25 || _drawing is not null)
            return;

        string estimate = renderer.GpuTimeEstimated ? "~" : "";
        string gpu = _gpuSamples == 0 ? "N/A" :
            string.Create(CultureInfo.InvariantCulture, $"{estimate}{_gpuTime / _gpuSamples:F1} ms");
        string text = string.Create(CultureInfo.InvariantCulture,
            $"FPS {_frames / seconds,3:F0}   CPU {_cpuTime / _frames,4:F1} ms   GPU {gpu,7}");
        _drawing = DrawAsync(extents, text, _pixels);
        Reset(now);
    }

    private void Reset(long start)
    {
        _start = start;
        _frames = _gpuSamples = 0;
        _cpuTime = _gpuTime = 0;
    }

    private static Task<(MapRenderPixelExtent Size, byte[] Pixels)> DrawAsync(
        MapRenderSurfaceExtents extents, string text, byte[] pixels) => Task.Run(() =>
    {
        float scale = (float)extents.HostFramebuffer.Width / extents.SceneTarget.Width;
        string family = OperatingSystem.IsMacOS() ? "Menlo" : OperatingSystem.IsWindows() ? "Consolas" : "monospace";
        using var typeface = SKTypeface.FromFamilyName(family, SKFontStyle.Bold);
        using var font = new SKFont(typeface, 14 * scale);
        float margin = 12 * scale;
        int width = (int)MathF.Ceiling(font.MeasureText(text) + margin + 20 * scale);
        int height = (int)MathF.Ceiling(margin + 32 * scale);
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = new SKColor(12, 15, 19, 216), IsAntialias = true };
        canvas.DrawRect(margin, margin, width - margin, height - margin, paint);
        paint.Color = SKColors.White;
        float baseline = (height + margin - font.Metrics.Ascent - font.Metrics.Descent) / 2;
        canvas.DrawText(text, margin + 10 * scale, baseline, SKTextAlign.Left, font, paint);
        var source = bitmap.GetPixelSpan();
        if (pixels.Length != source.Length) pixels = new byte[source.Length];
        source.CopyTo(pixels);
        return (new MapRenderPixelExtent(width, height), pixels);
    });
}
