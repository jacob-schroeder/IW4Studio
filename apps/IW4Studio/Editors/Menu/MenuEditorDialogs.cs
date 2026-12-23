using Avalonia.Controls;
using IW4.Studio.Desktop.Editors.AssetReferences;
using IW4.Studio.Desktop.Editors.Menu.Behavior;
using IW4.Studio.Desktop.ViewModels.Menu;

namespace IW4.Studio.Desktop.Editors.Menu;

/// <summary>
/// View-owned modal launcher shared by Menu and MenuFile editors. Documents
/// remain unaware of Avalonia; both hosts use the same isolated draft and
/// atomic apply boundary.
/// </summary>
internal static class MenuEditorDialogs
{
    internal static void Attach(Control view, MenuEditorDialogRequests requests, AssetReferencePickerService picker)
    {
        requests.AssetRequested += async row =>
        {
            if (TopLevel.GetTopLevel(view) is Window owner)
                await picker.ShowAsync(owner, row);
        };
        requests.ItemBehaviorRequested += async request =>
        {
            if (TopLevel.GetTopLevel(view) is Window owner)
                await ShowAsync(owner, request);
        };
        requests.MenuBehaviorRequested += async request =>
        {
            if (TopLevel.GetTopLevel(view) is Window owner)
                await ShowAsync(owner, request);
        };
    }

    private static async Task ShowAsync(
        Window owner,
        MenuItemBehaviorEditRequestedEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(request);

        var session = new MenuItemBehaviorBuilderSessionViewModel(
            request.Value,
            request.ItemTitle,
            request.ExpressionSupport,
            request.SupportsListBoxDoubleClick,
            request.MenuNames,
            request.ItemNames);
        var window = new MenuItemBehaviorBuilderWindow(
            session,
            request.Apply);
        _ = await window.ShowDialog<bool>(owner);
    }

    private static async Task ShowAsync(
        Window owner,
        MenuDefinitionBehaviorEditRequestedEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(request);

        var session = new MenuItemBehaviorBuilderSessionViewModel(
            request.Value,
            request.MenuTitle,
            request.ExpressionSupport,
            request.MenuNames,
            request.ItemNames);
        var window = new MenuItemBehaviorBuilderWindow(
            session,
            request.Apply);
        _ = await window.ShowDialog<bool>(owner);
    }
}
