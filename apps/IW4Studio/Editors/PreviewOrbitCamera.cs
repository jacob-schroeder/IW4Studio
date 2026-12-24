using Avalonia;
using Avalonia.Controls;

namespace IW4.Studio.Desktop.Editors;

internal sealed class PreviewOrbitCamera
{
    private readonly PreviewOrbitInput _input;
    private readonly Action _redraw;
    private readonly (float Yaw, float Pitch, float Zoom) _initial;

    internal PreviewOrbitCamera(
        Control preview,
        (float Yaw, float Pitch, float Zoom) initial,
        Action redraw,
        Action<Vector>? pan = null)
    {
        _input = new PreviewOrbitInput(preview, Rotate, Scale, pan);
        _initial = initial;
        _redraw = redraw;
        (Yaw, Pitch, Zoom) = initial;
        preview.SizeChanged += (_, _) => _redraw();
        AttachInput(preview);
    }

    internal float Yaw { get; private set; }
    internal float Pitch { get; private set; }
    internal float Zoom { get; private set; }
    internal float PitchLimit { get; init; } = MathF.PI * 0.48f;
    internal float MinZoom { get; init; } = 0.35f;
    internal float MaxZoom { get; init; } = 12f;

    internal void Reset((float Yaw, float Pitch, float Zoom)? view = null)
    {
        (Yaw, Pitch, Zoom) = view ?? _initial;
        _redraw();
    }

    internal void AttachInput(Control input) => _input.Attach(input);

    private void Rotate(Vector delta)
    {
        Yaw += (float)delta.X * 0.01f;
        Pitch = Math.Clamp(Pitch + (float)delta.Y * 0.01f, -PitchLimit, PitchLimit);
        _redraw();
    }

    private void Scale(double wheel)
    {
        Zoom = Math.Clamp(Zoom * MathF.Exp((float)wheel * 0.14f), MinZoom, MaxZoom);
        _redraw();
    }
}
