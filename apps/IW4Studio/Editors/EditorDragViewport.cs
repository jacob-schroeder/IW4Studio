using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace IW4.Studio.Desktop.Editors;

public abstract class EditorDragViewport : Control
{
    protected int HotAxis { get; private set; } = -1;
    protected abstract int HitGrip(Point point);
    protected virtual bool HandlesDragMovement => false;
    protected abstract IPointer? ActiveDragPointer { get; }
    protected abstract void MoveActiveDrag(Point point);
    protected abstract void EndActiveDrag(bool cancel);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point point = e.GetPosition(this);
        if (ActiveDragPointer is not { } pointer)
        {
            int axis = HitGrip(point);
            if (HotAxis == axis) return;
            HotAxis = axis;
            InvalidateVisual();
            return;
        }

        if (pointer != e.Pointer) return;
        MoveActiveDrag(point);
        if (HandlesDragMovement) e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ActiveDragPointer is not { } pointer || pointer != e.Pointer) return;
        MoveActiveDrag(e.GetPosition(this));
        FinishDrag(pointer, cancel: false);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ActiveDragPointer is { } pointer) FinishDrag(pointer, cancel: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape || ActiveDragPointer is not { } pointer) return;
        FinishDrag(pointer, cancel: true);
        e.Handled = true;
    }

    private void FinishDrag(IPointer pointer, bool cancel)
    {
        HotAxis = -1;
        try
        {
            EndActiveDrag(cancel);
        }
        finally
        {
            if (pointer.Captured == this) pointer.Capture(null);
            InvalidateVisual();
        }
    }
}
