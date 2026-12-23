using IW4.Game.Assets.Menu;

namespace IW4.Studio.Documents.MenuEditing;

/// <summary>
/// Single source of defaults for new items and item-type changes. The shape
/// always matches the engine union arm and fixed-array requirements.
/// </summary>
public static class MenuItemDefaults
{
    public static MenuItemValue CreateValue(
        ItemDefType type,
        int imageTrack,
        string? name = null)
    {
        var emptyRect = new MenuRectangleValue(
            0,
            0,
            0,
            0,
            HorizontalAlign.HORIZONTAL_ALIGN_SUBLEFT,
            VerticalAlign.VERTICAL_ALIGN_SUBTOP);
        var windowRect = emptyRect with { Width = 100, Height = 30 };
        var window = new MenuWindowValue(
            name,
            windowRect,
            windowRect,
            null,
            WindowStyle.WINDOW_STYLE_EMPTY,
            WindowBorder.WINDOW_BORDER_NONE,
            default,
            0,
            0,
            WindowStaticFlags.None,
            MenuSnapshotFactory.ReadOnly(Enumerable.Repeat(WindowDynamicFlags.None, 4)),
            new MenuColorValue(1, 1, 1, 1),
            new MenuColorValue(0, 0, 0, 0),
            new MenuColorValue(1, 1, 1, 1),
            new MenuColorValue(1, 1, 1, 1),
            new MenuColorValue(1, 1, 1, 1),
            null);

        return new MenuItemValue(
            window,
            MenuSnapshotFactory.ReadOnly(Enumerable.Repeat(emptyRect, 4)),
            type,
            (int)type,
            0,
            0,
            0,
            0,
            0,
            0.55f,
            0,
            0,
            0,
            null,
            0,
            null,
            null,
            null,
            0,
            null,
            0,
            MenuSnapshotFactory.ReadOnly(Enumerable.Repeat(0, 4)),
            imageTrack,
            new MenuColorValue(0, 0, 0, 0),
            0,
            CreatePayload(type),
            EmptyBehavior);
    }

    public static MenuItemValue ChangeType(
        MenuItemValue item,
        ItemDefType type)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type));
        return item with
        {
            Window = item.Window with
            {
                DynamicFlags = MenuSnapshotFactory.ReadOnly(item.Window.DynamicFlags)
            },
            TextRectangles = MenuSnapshotFactory.ReadOnly(item.TextRectangles),
            CursorPositions = MenuSnapshotFactory.ReadOnly(item.CursorPositions),
            Type = type,
            DataType = (int)type,
            Payload = CreatePayload(type)
        };
    }

    public static MenuItemPayloadValue CreatePayload(ItemDefType type) =>
        type switch
        {
            _ when ItemDefTypeData.UsesEditField(type) => new MenuEditFieldPayloadValue(
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0),
            ItemDefType.ListBox => new MenuListBoxPayloadValue(
                0,
                0,
                0,
                0,
                0,
                MenuSnapshotFactory.ReadOnly(Enumerable.Repeat(
                    new MenuListBoxColumnValue(0, 0, 0, 0), 16)),
                false,
                false,
                0,
                new MenuColorValue(0, 0, 0, 0),
                null,
                false),
            ItemDefType.Multi => new MenuMultiPayloadValue(
                0,
                0,
                MenuSnapshotFactory.ReadOnly(Enumerable.Repeat(
                    new MenuMultiEntryValue(null, null, 0), MultiDef.EntryCapacity))),
            ItemDefType.DvarEnum => new MenuDvarEnumPayloadValue(null),
            ItemDefType.NewsTicker => new MenuNewsTickerPayloadValue(0, 0, 0, 0),
            ItemDefType.TextScroll => MenuTextScrollPayloadValue.Instance,
            _ when Enum.IsDefined(type) => MenuNoItemPayloadValue.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

    private static MenuItemBehaviorSummary EmptyBehavior { get; } = new(
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        false,
        0);
}
