using IW4.Studio.Desktop.Workbench.Selection;
using Material.Icons;

namespace IW4.Studio.Desktop.Workbench.Tools;

public interface IStreamedAssetEntry
{
    MaterialIconKind Icon { get; }
    string DisplayName { get; }
    string OwningFastFileName { get; }
    string PackageText { get; }
    string SizeText { get; }
    WorkbenchAssetSelection ToSelection();
}
