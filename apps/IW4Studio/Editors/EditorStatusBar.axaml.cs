using Avalonia.Controls;

namespace IW4.Studio.Desktop.Editors;

public sealed partial class EditorStatusBar : Grid
{
    public EditorStatusBar() => InitializeComponent();

    internal void Update(string assetName, string status)
    {
        AssetName.Text = assetName;
        Status.Text = status;
    }
}
