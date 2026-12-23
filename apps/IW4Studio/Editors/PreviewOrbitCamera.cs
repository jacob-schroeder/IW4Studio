using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace IW4.Studio.Desktop.Editors;

internal sealed class PreviewOrbitCamera
{
    private readonly Control _preview;
    private readonly Action _redraw;
    private readonly Action<Vector>? _pan;
    private readonly (float Yaw, float Pitch, float Zoom) _initial;
    private Control? _input;
    private IPointer? _pointer;
    private Point _lastPosition;
    private bool _panning;

    internal PreviewOrbitCamera(
        Control preview,
        (float Yaw, float Pitch, float Zoom) initial,
        Action redraw,
        Action<Vector>? pan = null)
    {
        _preview = preview;
        _initial = initial;
        _redraw = redraw;
        _pan = pan;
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

    // Model editors can route input through a separate transparent surface.
    // Rendering, focus and size changes still belong to the preview.
    internal void AttachInput(Control input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ReferenceEquals(_input, input))
            return;

        if (_input is not null)
        {
            _input.PointerPressed -= Pressed;
            _input.PointerMoved -= Moved;
            _input.PointerReleased -= Released;
            _input.PointerCaptureLost -= CaptureLost;
            _input.PointerWheelChanged -= WheelChanged;
            _pointer?.Capture(null);
            _pointer = null;
        }

        _input = input;
        input.PointerPressed += Pressed;
        input.PointerMoved += Moved;
        input.PointerReleased += Released;
        input.PointerCaptureLost += CaptureLost;
        input.PointerWheelChanged += WheelChanged;
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null || sender is not Control input)
            return;

        PointerPointProperties buttons = e.GetCurrentPoint(input).Properties;
        _panning = !buttons.IsLeftButtonPressed;
        if (_panning && (_pan is null || !(buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed)))
            return;

        _preview.Focus(NavigationMethod.Pointer, e.KeyModifiers);
        _pointer = e.Pointer;
        _lastPosition = e.GetPosition(input);
        e.Pointer.Capture(input);
        e.Handled = true;
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pointer) || sender is not Control input)
            return;

        Point position = e.GetPosition(input);
        Vector delta = position - _lastPosition;
        _lastPosition = position;
        if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y))
            return;

        if (_panning)
        {
            _pan?.Invoke(delta);
        }
        else
        {
            Yaw += (float)delta.X * 0.01f;
            Pitch = Math.Clamp(Pitch + (float)delta.Y * 0.01f, -PitchLimit, PitchLimit);
        }
        _redraw();
        e.Handled = true;
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pointer))
            return;

        _pointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void CaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(e.Pointer, _pointer))
            _pointer = null;
    }

    private void WheelChanged(object? sender, PointerWheelEventArgs e)
    {
        double wheel = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (!double.IsFinite(wheel) || wheel == 0)
            return;

        Zoom = Math.Clamp(Zoom * MathF.Exp((float)wheel * 0.14f), MinZoom, MaxZoom);
        _redraw();
        e.Handled = true;
    }
}
