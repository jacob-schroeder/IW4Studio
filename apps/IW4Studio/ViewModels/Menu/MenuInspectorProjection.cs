using System.Globalization;
using IW4.Game.Assets.Menu;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors.Inspector;
using IW4.Studio.Documents.MenuEditing;

namespace IW4.Studio.Desktop.ViewModels.Menu;

/// <summary>
/// Explicit Menu-to-Properties projection. Every writable row creates one of
/// the closed Studio Menu edits; no reflection or serialized graph mutation
/// occurs in Desktop.
/// </summary>
internal static partial class MenuInspectorProjection
{
    private static Action<TValue>? Adapt<TModel, TValue>(
        Action<Func<TModel, TModel>>? update,
        Func<TModel, TValue, TModel> change) =>
        update is null
            ? null
            : value => update(current => change(current, value));

    private static Action<TValue>? AdaptPayload<TPayload, TValue>(
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<TPayload, TValue, TPayload> change)
        where TPayload : MenuItemPayloadValue =>
        Adapt(update, (MenuItemValue current, TValue value) =>
            current.Payload is TPayload payload
                ? current with { Payload = change(payload, value) }
                : throw ChangedPayload());

    public static InspectorSelectionViewModel Create(
        MenuDesignerViewModel designer,
        MenuEditorSnapshot snapshot,
        MenuOutlineNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(designer);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(node);

        return node.Kind switch
        {
            MenuOutlineNodeKind.Menu => Menu(designer, snapshot),
            MenuOutlineNodeKind.Window => Window(
                designer,
                snapshot.Window.Value,
                isRoot: true,
                title: "Root Window",
                update: designer.IsEditable
                    ? designer.UpdateRootWindow
                    : null),
            MenuOutlineNodeKind.Items => Items(snapshot),
            MenuOutlineNodeKind.Item when node.NodeId is { } itemId =>
                Item(designer, snapshot, itemId),
            _ => throw new InvalidDataException(
                $"Unknown Menu outline selection '{node.Kind}'.")
        };
    }
}
