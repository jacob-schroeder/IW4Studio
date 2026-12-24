using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace IW4.Studio.Desktop.Editors;

internal sealed class PreviewOrbitInput(
    Control preview,
    Action<Vector> rotate,
    Action<double> zoom,
    Action<Vector>? pan = null,
    bool rightButtonOrbit = false)
{
    private Control? _input;
    private IPointer? _pointer;
    private Point _lastPosition;
    private bool _panning;

    // Model editors can route input through a separate transparent surface.
    // Rendering, focus and size changes still belong to the preview.
    internal void Attach(Control input)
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
        _panning = !(rightButtonOrbit ? buttons.IsRightButtonPressed : buttons.IsLeftButtonPressed);
        if (_panning && (pan is null || !(buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed)))
            return;

        preview.Focus(NavigationMethod.Pointer, e.KeyModifiers);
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
            pan?.Invoke(delta);
        else
            rotate(delta);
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

        zoom(wheel);
        e.Handled = true;
    }
}
