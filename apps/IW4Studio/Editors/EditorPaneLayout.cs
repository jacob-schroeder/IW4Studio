using Avalonia.Controls;

namespace IW4.Studio.Desktop.Editors;

internal static class EditorPaneLayout
{
    internal static void StackWhenNarrow(
        Grid panes,
        Control inspector,
        double breakpoint,
        string stackedRows = "3*,2*",
        double rowSpacing = 8)
    {
        ColumnDefinitions columns = panes.ColumnDefinitions;
        RowDefinitions rows = panes.RowDefinitions;
        double spacing = panes.RowSpacing;
        panes.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < breakpoint;
            if (stacked == (Grid.GetRow(inspector) == 1))
                return;

            panes.ColumnDefinitions = stacked ? new ColumnDefinitions("*") : columns;
            panes.RowDefinitions = stacked ? new RowDefinitions(stackedRows) : rows;
            panes.RowSpacing = stacked ? rowSpacing : spacing;
            Grid.SetColumn(inspector, stacked ? 0 : 1);
            Grid.SetRow(inspector, stacked ? 1 : 0);
        };
    }
}
