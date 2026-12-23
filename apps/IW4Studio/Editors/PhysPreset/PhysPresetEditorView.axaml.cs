using Avalonia.Controls;
using Avalonia.Interactivity;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.PhysPreset;

public sealed partial class PhysPresetEditorView : UserControl
{
    public PhysPresetEditorView()
    {
        InitializeComponent();
        EditorPaneLayout.StackWhenNarrow(Panes, PropertiesPane, 640, stackedRows: "Auto,*");
    }

    private void Apply_Click(object? sender, RoutedEventArgs args) =>
        (DataContext as PhysPresetEditorViewModel)?.ApplyChanges();

    private void Revert_Click(object? sender, RoutedEventArgs args) =>
        (DataContext as PhysPresetEditorViewModel)?.Revert();
}
