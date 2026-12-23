using Avalonia.Controls;
using Avalonia.Layout;
using Material.Icons;
using Material.Icons.Avalonia;

namespace IW4.Studio.Desktop.Editors;

internal sealed class EditorActionLabel : StackPanel
{
    private readonly MaterialIcon _icon = new() { Width = 15, Height = 15 };
    private readonly TextBlock _label = new();

    public EditorActionLabel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        Children.Add(_icon);
        Children.Add(_label);
    }

    public MaterialIconKind? Icon
    {
        get => _icon.Kind;
        set => _icon.Kind = value;
    }

    public string? Text
    {
        get => _label.Text;
        set => _label.Text = value;
    }
}
