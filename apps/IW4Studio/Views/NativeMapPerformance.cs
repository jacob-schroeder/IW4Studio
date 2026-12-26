using System.Diagnostics;
using System.Globalization;
using IW4.Render;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Editors.Sound;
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

    internal void Update(WebGpuMapRenderer renderer, MapRenderSurfaceExtents extents,
        NativeMapRenderInteraction interaction)
    {
        if (!interaction.ShowPerformance)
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
        bool walking = interaction.Walking;
        string? weaponName = interaction.WeaponName;
        bool mouseCaptured = interaction.MouseCaptured;
        int lookSpeedPercent = interaction.LookSpeedPercent;
        string? navigationHint = interaction.NavigationHint;
        string? weaponHint = interaction.WeaponHint;
        string audio = SoundPreviewPlayer.IsPlatformSupported
            ? interaction.Muted ? "M unmute" : "M mute"
            : "Audio unavailable";
        string[] controls = walking
            ?
            [
                weaponName is null ? "V equip weapon" : $"Weapon - {weaponName}",
                "WASD move   Shift sprint   Space jump",
                "Tap C crouch/stand   Hold C prone",
                mouseCaptured ? "Mouse look   Left/Right turn" : "Middle drag look   Left/Right turn",
                $"- / = look speed ({lookSpeedPercent}%)   {audio}",
                weaponName is null ? "" : "Left click fire   Hold right click to aim",
                weaponName is null ? "" : "R reload   V weapons",
                "Home reset   P pick/copy   F/Esc fly   F12 hide",
                weaponHint ?? ""
            ]
            :
            [
                "WASD move   Shift fast   Up/Down rise/fall",
                $"Left drag look   Left/Right turn   {audio}",
                "P pick/copy   Esc close   F12 hide",
                navigationHint ?? "F walk"
            ];
        _drawing = DrawAsync(extents, text, walking ? "Walk controls" : "Fly controls",
            controls, _pixels);
        Reset(now);
    }

    private void Reset(long start)
    {
        _start = start;
        _frames = _gpuSamples = 0;
        _cpuTime = _gpuTime = 0;
    }

    private static Task<(MapRenderPixelExtent Size, byte[] Pixels)> DrawAsync(
        MapRenderSurfaceExtents extents, string performance, string title,
        string[] controls, byte[] pixels) => Task.Run(() =>
    {
        float scale = (float)extents.HostFramebuffer.Width / extents.SceneTarget.Width;
        string family = OperatingSystem.IsMacOS() ? "Menlo" : OperatingSystem.IsWindows() ? "Consolas" : "monospace";
        using var typeface = SKTypeface.FromFamilyName(family, SKFontStyle.Bold);
        using var regularTypeface = SKTypeface.FromFamilyName(family);
        using var font = new SKFont(typeface, 14 * scale);
        using var controlsFont = new SKFont(regularTypeface, 12 * scale);
        float margin = 12 * scale;
        float maxTextWidth = MathF.Max(1, MathF.Min(500 * scale,
            extents.HostFramebuffer.Width - 2 * margin - 20 * scale));
        var performanceLines = new List<string>();
        WrapLine(performance, font, maxTextWidth, performanceLines);
        var titleLines = new List<string>();
        WrapLine(title, font, maxTextWidth, titleLines);
        var controlLines = new List<string>();
        foreach (string control in controls)
            if (!string.IsNullOrWhiteSpace(control))
                WrapLine(control, controlsFont, maxTextWidth, controlLines);

        float textWidth = 0;
        foreach (string line in performanceLines)
            textWidth = MathF.Max(textWidth, font.MeasureText(line));
        foreach (string line in titleLines)
            textWidth = MathF.Max(textWidth, font.MeasureText(line));
        foreach (string line in controlLines)
            textWidth = MathF.Max(textWidth, controlsFont.MeasureText(line));
        int width = (int)MathF.Ceiling(margin + 20 * scale + MathF.Min(textWidth, maxTextWidth));
        int height = (int)MathF.Ceiling(margin + 20 * scale +
            performanceLines.Count * 18 * scale + 7 * scale + titleLines.Count * 19 * scale +
            controlLines.Count * 16 * scale);
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = new SKColor(12, 15, 19, 216), IsAntialias = true };
        canvas.DrawRect(margin, margin, width - margin, height - margin, paint);
        float x = margin + 10 * scale;
        float y = margin + 10 * scale - font.Metrics.Ascent;
        paint.Color = SKColors.White;
        foreach (string line in performanceLines)
        {
            canvas.DrawText(line, x, y, SKTextAlign.Left, font, paint);
            y += 18 * scale;
        }
        y += 7 * scale;
        foreach (string line in titleLines)
        {
            canvas.DrawText(line, x, y, SKTextAlign.Left, font, paint);
            y += 19 * scale;
        }
        paint.Color = new SKColor(225, 230, 235);
        foreach (string line in controlLines)
        {
            canvas.DrawText(line, x, y, SKTextAlign.Left, controlsFont, paint);
            y += 16 * scale;
        }
        var source = bitmap.GetPixelSpan();
        if (pixels.Length != source.Length) pixels = new byte[source.Length];
        source.CopyTo(pixels);
        return (new MapRenderPixelExtent(width, height), pixels);
    });

    private static void WrapLine(string line, SKFont font, float maxWidth, List<string> output)
    {
        if (font.MeasureText(line) <= maxWidth)
        {
            output.Add(line);
            return;
        }

        string current = "";
        foreach (string word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (font.MeasureText(word) > maxWidth)
            {
                if (current.Length > 0)
                {
                    output.Add(current);
                    current = "";
                }
                int start = 0;
                while (start < word.Length)
                {
                    int length = 1;
                    while (start + length < word.Length &&
                        font.MeasureText(word.Substring(start, length + 1)) <= maxWidth)
                        length++;
                    string part = word.Substring(start, length);
                    start += length;
                    if (start < word.Length)
                        output.Add(part);
                    else
                        current = part;
                }
                continue;
            }
            string next = current.Length == 0 ? word : $"{current} {word}";
            if (current.Length > 0 && font.MeasureText(next) > maxWidth)
            {
                output.Add(current);
                current = word;
            }
            else
                current = next;
        }
        if (current.Length > 0)
            output.Add(current);
    }
}
