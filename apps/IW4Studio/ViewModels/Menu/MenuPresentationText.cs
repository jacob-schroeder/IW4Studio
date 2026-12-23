using IW4.Studio.Documents;
using IW4.Studio.Documents.MenuEditing;
using IW4.Studio.Documents.MenuEditing.Behavior.Expressions;
using IW4.Studio.Desktop.Rendering;

namespace IW4.Studio.Desktop.ViewModels.Menu;

/// <summary>
/// Formats menu labels, access states and provider errors without changing authored values.
/// </summary>
internal static class MenuPresentationText
{
    internal static string AuthorityText(
        MenuAuthorityResolutionSnapshot? resolution,
        bool canEditHere) => (resolution?.Kind, canEditHere) switch
    {
        (MenuAuthorityResolutionKind.Editable, true) => "Editable",
        (MenuAuthorityResolutionKind.Editable, false) => "Read-only here",
        (MenuAuthorityResolutionKind.ReadOnlyProvider, _) => "Read-only dependency",
        (MenuAuthorityResolutionKind.Conflict, _) => "Conflict",
        (MenuAuthorityResolutionKind.Unavailable, _) => "Unavailable",
        _ => "—"
    };

    internal static IReadOnlyList<AssetValidationIssue> ProviderDiagnostic(
        InvalidDataException exception) =>
    [
        new("provider", exception.Message, AssetValidationSeverity.Error)
    ];

    public static string MenuTitle(string? name) =>
        !string.IsNullOrWhiteSpace(name) ? name : "Menu";

    public static string OutlineTitle(MenuItemSnapshot item, int index, IMenuTextResourceResolver? resolver)
    {
        MenuItemValue value = item.Value;
        if (!string.IsNullOrWhiteSpace(value.Window.Name))
            return value.Window.Name;
        if (!string.IsNullOrWhiteSpace(value.Text))
        {
            if (value.Text.StartsWith('@') && resolver?.ResolveText(value.Text) is { IsResolved: true } translation &&
                !string.IsNullOrWhiteSpace(translation.DisplayText))
                return translation.DisplayText;
            return value.Text;
        }
        if (item.Behavior.Expressions.Text.Value is { } expression &&
            BehaviorExpressionFormatter.Format(expression).Value is { Length: > 0 } formula)
            return formula;
        if (!string.IsNullOrWhiteSpace(value.Dvar))
            return value.Dvar;
        if (!string.IsNullOrWhiteSpace(value.Window.BackgroundMaterialName))
            return value.Window.BackgroundMaterialName;
        if (!string.IsNullOrWhiteSpace(value.Window.Group))
            return $"{value.Window.Group} - {value.Type}";
        return ItemTitle(value, index);
    }

    public static string ItemTitle(MenuItemValue value, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!string.IsNullOrWhiteSpace(value.Window.Name))
            return value.Window.Name;
        if (!string.IsNullOrWhiteSpace(value.Text))
            return value.Text;
        return index is { } itemIndex
            ? $"{value.Type} {itemIndex + 1:N0}"
            : value.Type.ToString();
    }
}
