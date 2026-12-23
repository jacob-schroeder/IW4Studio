using Avalonia.Controls;
using IW4.Studio.Desktop.Editors.AssetReferences;
using IW4.Studio.Desktop.ViewModels.Menu;

namespace IW4.Studio.Desktop.Editors.Menu;

public sealed partial class MenuEditorView : UserControl
{
    public MenuEditorView() => InitializeComponent();

    internal MenuEditorView(
        MenuEditorViewModel viewModel,
        AssetReferencePickerService assetReferencePicker)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(assetReferencePicker);
        DataContext = viewModel;
        MenuEditorDialogs.Attach(this, viewModel.Dialogs, assetReferencePicker);
    }
}
