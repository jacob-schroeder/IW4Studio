using IW4.Studio.Desktop.Editors.Inspector;

namespace IW4.Studio.Desktop.ViewModels.Menu;

internal sealed class MenuEditorDialogRequests
{
    internal event Action<InspectorAssetReferencePropertyRowViewModel>? AssetRequested;
    internal event Action<MenuItemBehaviorEditRequestedEventArgs>? ItemBehaviorRequested;
    internal event Action<MenuDefinitionBehaviorEditRequestedEventArgs>? MenuBehaviorRequested;

    internal void SelectAsset(InspectorAssetReferencePropertyRowViewModel row) => AssetRequested?.Invoke(row);
    internal void EditItemBehavior(MenuItemBehaviorEditRequestedEventArgs request) => ItemBehaviorRequested?.Invoke(request);
    internal void EditMenuBehavior(MenuDefinitionBehaviorEditRequestedEventArgs request) => MenuBehaviorRequested?.Invoke(request);
}
