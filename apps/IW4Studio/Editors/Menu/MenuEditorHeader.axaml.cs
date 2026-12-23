using Avalonia.Controls;
using Avalonia.Interactivity;
using IW4.Studio.Desktop.ViewModels.Menu;

namespace IW4.Studio.Desktop.Editors.Menu;

public sealed partial class MenuEditorHeader : UserControl
{
    public MenuEditorHeader() => InitializeComponent();

    private void ApplyChangesButton_Click(object? sender, RoutedEventArgs e) =>
        _ = (DataContext as MenuEditorHostViewModel)?.Designer.ApplyStagedInput();
}
