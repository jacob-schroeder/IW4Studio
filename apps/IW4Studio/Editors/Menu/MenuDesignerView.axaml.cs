using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Desktop.ViewModels.Menu;

namespace IW4.Studio.Desktop.Editors.Menu;

public sealed partial class MenuDesignerView : UserControl
{
    public MenuDesignerView()
    {
        InitializeComponent();
        Workspace.PaneOpened += (_, _) => BrowseButton.Content = "Hide navigator";
        Workspace.PaneClosed += (_, _) => BrowseButton.Content = NavigationCaption;
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 780;
            if (compact == CompactToolbar.IsVisible)
                return;

            CompactToolbar.IsVisible = compact;
            Workspace.DisplayMode = compact ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
            Workspace.IsPaneOpen = !compact;
        };
    }

    public Control? NavigationPane
    {
        get => Workspace.Pane as Control;
        set => Workspace.Pane = value;
    }

    public string NavigationCaption { get; set; } = "Browse items";

    internal static MenuDesignerView? ClipboardTarget(Control control) =>
        control is MenuPreviewControl || control.FindAncestorOfType<MenuOutlineView>(includeSelf: true) is not null
            ? control.FindAncestorOfType<MenuDesignerView>()
            : null;

    internal ViewModelCommand? ClipboardCommand(bool copy) =>
        DataContext is MenuDesignerViewModel designer
            ? copy ? designer.CopyItemsCommand : designer.PasteItemsCommand
            : null;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
            e.Key is not (Key.C or Key.V) || e.Source is not Control control ||
            ClipboardTarget(control) != this || ClipboardCommand(e.Key == Key.C) is not { } command)
            return;

        command.Execute(null);
        e.Handled = true;
    }

    private void Browse_Click(object? sender, RoutedEventArgs e) =>
        Workspace.IsPaneOpen = !Workspace.IsPaneOpen;
}
