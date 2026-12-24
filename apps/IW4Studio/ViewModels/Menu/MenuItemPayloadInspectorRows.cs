using IW4.Studio.Desktop.Editors.Inspector;
using IW4.Studio.Documents.MenuEditing;

namespace IW4.Studio.Desktop.ViewModels.Menu;

internal static partial class MenuInspectorProjection
{
    private static InspectorFloatPropertyRowViewModel PayloadFloat(
        string label, string path, float value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuEditFieldPayloadValue, float, MenuEditFieldPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorIntegerPropertyRowViewModel PayloadInteger(
        string label, string path, int value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuEditFieldPayloadValue, int, MenuEditFieldPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorChoicePropertyRowViewModel PayloadBinary(
        string label, string path, int value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuEditFieldPayloadValue, int, MenuEditFieldPayloadValue> change) =>
        BinaryChoice(label, path, value, AdaptPayload(update, change));

    private static InspectorFloatPropertyRowViewModel ListFloat(
        string label, string path, float value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuListBoxPayloadValue, float, MenuListBoxPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorIntegerPropertyRowViewModel ListInteger(
        string label, string path, int value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuListBoxPayloadValue, int, MenuListBoxPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorBooleanPropertyRowViewModel ListBoolean(
        string label, string path, bool value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuListBoxPayloadValue, bool, MenuListBoxPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorChoicePropertyRowViewModel ListBinary(
        string label, string path, int value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuListBoxPayloadValue, int, MenuListBoxPayloadValue> change) =>
        BinaryChoice(label, path, value, AdaptPayload(update, change));

    private static InspectorIntegerPropertyRowViewModel ListColumnInteger(
        string label, string path, int value, int columnIndex,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuListBoxColumnValue, int, MenuListBoxColumnValue> change) =>
        new(label, path, value, AdaptPayload(update,
            (MenuListBoxPayloadValue payload, int number) => payload with
            {
                Columns = ReplaceAt(
                    payload.Columns,
                    columnIndex,
                    change(payload.Columns[columnIndex], number))
            }));

    private static InspectorTextPropertyRowViewModel MultiText(
        string label, string path, string? value, int entryIndex,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuMultiEntryValue, string?, MenuMultiEntryValue> change) =>
        Text(label, path, value, AdaptPayload(update,
            (MenuMultiPayloadValue payload, string text) => payload with
            {
                Entries = ReplaceAt(
                    payload.Entries,
                    entryIndex,
                    change(payload.Entries[entryIndex], EmptyToNull(text)))
            }));

    private static InspectorFloatPropertyRowViewModel MultiFloat(
        string label, string path, float value, int entryIndex,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuMultiEntryValue, float, MenuMultiEntryValue> change) =>
        new(label, path, value, AdaptPayload(update,
            (MenuMultiPayloadValue payload, float number) => payload with
            {
                Entries = ReplaceAt(
                    payload.Entries,
                    entryIndex,
                    change(payload.Entries[entryIndex], number))
            }));

    private static InspectorIntegerPropertyRowViewModel TickerInteger(
        string label, string path, int value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuNewsTickerPayloadValue, int, MenuNewsTickerPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));

    private static InspectorFloatPropertyRowViewModel TickerFloat(
        string label, string path, float value,
        Action<Func<MenuItemValue, MenuItemValue>>? update,
        Func<MenuNewsTickerPayloadValue, float, MenuNewsTickerPayloadValue> change) =>
        new(label, path, value, AdaptPayload(update, change));
}
