using Avalonia.Controls;
using Avalonia.Interactivity;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed partial class MemoryBudgetView : UserControl
{
    public MemoryBudgetView() => InitializeComponent();

    private void SortAssets_Click(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: MemoryAssetColumn column } && DataContext is MemoryBudgetViewModel model)
        {
            model.Assets.SortBy(column);
            if (!model.Assets.IsEmpty) AssetList.ScrollIntoView(0);
        }
    }

    private void OpenAsset_Click(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: MemoryBudgetRow row } && DataContext is MemoryBudgetViewModel model)
            model.OpenAsset(row);
    }
}
