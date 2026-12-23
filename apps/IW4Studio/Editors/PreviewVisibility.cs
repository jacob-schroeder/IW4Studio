using Avalonia;
using Avalonia.VisualTree;

namespace IW4.Studio.Desktop.Editors;

// Avalonia exposes effective visibility but no public change event for it.
// Follow the current visual branch only while the preview is attached.
internal sealed class PreviewVisibility
{
    private readonly Action _changed;
    private Visual[] _branch = [];

    internal PreviewVisibility(Visual preview, Action changed)
    {
        _changed = changed;
        preview.AttachedToVisualTree += (_, _) =>
        {
            _branch = preview.GetVisualAncestors().Prepend(preview).ToArray();
            foreach (Visual visual in _branch)
                visual.PropertyChanged += VisibilityChanged;
            Refresh();
        };
        preview.DetachedFromVisualTree += (_, _) =>
        {
            foreach (Visual visual in _branch)
                visual.PropertyChanged -= VisibilityChanged;
            _branch = [];
            Refresh();
        };
    }

    internal bool IsVisible { get; private set; }

    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty)
            Refresh();
    }

    private void Refresh()
    {
        bool visible = _branch.Length != 0 && _branch.All(visual => visual.IsVisible);
        if (visible == IsVisible)
            return;

        IsVisible = visible;
        _changed();
    }
}
