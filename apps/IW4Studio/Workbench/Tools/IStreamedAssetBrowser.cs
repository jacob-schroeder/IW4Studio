using IW4.Studio.Desktop.ViewModels;
using Material.Icons;

namespace IW4.Studio.Desktop.Workbench.Tools;

public interface IStreamedAssetBrowser
{
    IReadOnlyList<IStreamedAssetEntry> VisibleEntries { get; }
    IStreamedAssetEntry? SelectedEntry { get; set; }
    bool IsEmpty { get; }
    MaterialIconKind EmptyIcon { get; }
    string EmptyMessage { get; }
    string SearchText { get; set; }
    string SearchPlaceholderText { get; }
    string ResultText { get; }
    bool HasError { get; }
    ViewModelCommand RetryCommand { get; }
}
