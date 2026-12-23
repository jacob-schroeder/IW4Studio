using IW4.Game.Assets.Menu;
using IW4.Studio.Documents.MenuEditing.Behavior;
using IW4.Studio.Documents.MenuEditing.Behavior.Expressions;
using IW4.Studio.Documents.MenuEditing.Debugging;

namespace IW4.Studio.Documents.MenuEditing;

internal static class MenuSnapshotFactory
{
    public static MenuEditorSnapshot Create(
        MenuDefAsset definition,
        MenuDocumentIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (definition.Items.Count != identity.Items.Count)
            throw new InvalidDataException(
                "Menu editor item identity count does not match the detached item table.");

        var expressionCodec = new MenuBehaviorExpressionCodec(
            definition.ExpressionDataValue);
        var behaviorCodec = new MenuItemBehaviorCodec(expressionCodec);
        var items = new MenuItemSnapshot[definition.Items.Count];
        for (int index = 0; index < items.Length; index++)
        {
            ItemDefAsset? item = definition.Items[index].Item;
            MenuItemIdentity itemIdentity = identity.Items[index];
            items[index] = new MenuItemSnapshot(
                itemIdentity.Id,
                itemIdentity.WindowId,
                item is not null,
                item is null
                    ? MenuItemDefaults.CreateValue(ItemDefType.Text, definition.ImageTrack)
                    : ItemValue(item),
                item is null ? MenuItemBehaviorBindings.Empty : behaviorCodec.Import(item));
        }

        return new MenuEditorSnapshot(
            identity.Id,
            Settings(definition),
            new MenuWindowSnapshot(identity.WindowId, Window(definition.Window)),
            items,
            behaviorCodec.Import(definition),
            new MenuBehaviorSummary(
                definition.OnOpenSet is not null,
                definition.OnCloseRequestSet is not null,
                definition.OnCloseSet is not null,
                definition.OnEscSet is not null,
                definition.ExecKeyHandler is not null,
                definition.VisibleStatement is not null,
                definition.RectXStatement is not null,
                definition.RectYStatement is not null,
                definition.RectWStatement is not null,
                definition.RectHStatement is not null,
                definition.ExpressionDataValue is not null),
            expressionCodec.Support,
            MenuDebugProgramFactory.Create(definition, identity),
            true)
        {
            SourceItems = definition.Items
        };
    }

    internal static MenuSettingsValue Settings(MenuDefAsset value) => new(
        value.Font,
        value.Fullscreen,
        value.FontIndex,
        ReadOnly(value.CursorItems),
        value.FadeCycle,
        value.FadeClamp,
        value.FadeAmount,
        value.FadeInAmount,
        value.BlurRadius,
        value.AllowedBindingString,
        value.SoundNameString,
        value.ImageTrack,
        Color(value.FocusColor),
        ReadOnly(value.ScaleTransitions.Select(Transition)),
        ReadOnly(value.AlphaTransitions.Select(Transition)),
        ReadOnly(value.XTransitions.Select(Transition)),
        ReadOnly(value.YTransitions.Select(Transition)));

    internal static MenuWindowValue Window(WindowDef value) => new(
        value.Name,
        Rectangle(value.Rect),
        Rectangle(value.RectClient),
        value.Group,
        value.Style,
        value.Border,
        value.OwnerDraw,
        value.OwnerDrawFlags,
        value.BorderSize,
        value.StaticFlags,
        ReadOnly(value.DynamicFlags),
        Color(value.ForeColor),
        Color(value.BackColor),
        Color(value.BorderColor),
        Color(value.OutlineColor),
        Color(value.DisableColor),
        MenuAssetProjector.LogicalReferenceName(value.BackgroundMaterialName));

    internal static MenuItemValue ItemValue(ItemDefAsset value) => new(
        Window(value.Window),
        ReadOnly(value.TextRect.Select(Rectangle)),
        value.Type,
        value.DataType,
        value.Align,
        value.FontEnum,
        value.TextAlignMode,
        value.TextAlignX,
        value.TextAlignY,
        value.TextScale,
        value.TextStyle,
        value.GameMsgWindowIndex,
        value.GameMsgWindowMode,
        value.TextString,
        value.ItemFlags,
        value.DvarString,
        value.DvarTestString,
        value.EnableDvarString,
        value.DvarFlags,
        MenuAssetProjector.LogicalReferenceName(value.FocusSoundName),
        value.Special,
        ReadOnly(value.CursorPos),
        value.ImageTrack,
        Color(value.GlowColor),
        value.DecayActive,
        Payload(value),
        new MenuItemBehaviorSummary(
            value.MouseEnterTextSet is not null,
            value.MouseExitTextSet is not null,
            value.MouseEnterSet is not null,
            value.MouseExitSet is not null,
            value.ActionSet is not null,
            value.AcceptSet is not null,
            value.OnFocusSet is not null,
            value.LeaveFocusSet is not null,
            value.OnKeyHandler is not null,
            value.VisibleStatement is not null,
            value.DisabledStatement is not null,
            value.TextStatement is not null,
            value.MaterialStatement is not null,
            value.LoadedFloatExpressions.Count));

    private static MenuItemPayloadValue Payload(ItemDefAsset value) =>
        value.TypeData switch
        {
            EditFieldItemDefData => value.EditField is { } edit
                ? new MenuEditFieldPayloadValue(
                    edit.MinVal,
                    edit.MaxVal,
                    edit.DefVal,
                    edit.Range,
                    edit.MaxChars,
                    edit.MaxCharsGotoNext,
                    edit.MaxPaintChars,
                    edit.PaintOffset)
                : MenuNoItemPayloadValue.Instance,
            ListBoxItemDefData => value.ListBox is { } list
                ? new MenuListBoxPayloadValue(
                    list.DrawPadding,
                    list.ElementWidth,
                    list.ElementHeight,
                    list.ElementStyle,
                    list.NumColumns,
                    ReadOnly(list.ColumnInfo.Select(column =>
                        new MenuListBoxColumnValue(
                            column.Pos,
                            column.Width,
                            column.MaxChars,
                            column.Alignment))),
                    list.NotSelectable != 0,
                    list.NoScrollbars != 0,
                    list.UsePaging,
                    Color(list.SelectBorder),
                    MenuAssetProjector.LogicalReferenceName(list.SelectIconMaterialName),
                    list.DoubleClickSet is not null)
                : MenuNoItemPayloadValue.Instance,
            MultiItemDefData => value.Multi is { } multi
                ? new MenuMultiPayloadValue(
                    multi.Count,
                    multi.StrDef,
                    ReadOnly(Enumerable.Range(0, MultiDef.EntryCapacity)
                        .Select(index => new MenuMultiEntryValue(
                            ValueAt(multi.DvarListStrings, index),
                            ValueAt(multi.DvarStrStrings, index),
                            ValueAt(multi.DvarValue, index)))))
                : MenuNoItemPayloadValue.Instance,
            DvarEnumItemDefData => value.DvarEnumName is { } dvarName
                ? new MenuDvarEnumPayloadValue(dvarName)
                : MenuNoItemPayloadValue.Instance,
            NewsTickerItemDefData => value.NewsTicker is { } ticker
                ? new MenuNewsTickerPayloadValue(
                    ticker.FeedId,
                    ticker.Speed,
                    ticker.Spacing,
                    ticker.X)
                : MenuNoItemPayloadValue.Instance,
            TextScrollItemDefData => value.TextScroll is not null
                ? MenuTextScrollPayloadValue.Instance
                : MenuNoItemPayloadValue.Instance,
            NoItemDefData => MenuNoItemPayloadValue.Instance,
            null => throw new InvalidDataException("Menu item data has no union arm.")
        };

    private static MenuRectangleValue Rectangle(RectangleDef value) => new(
        value.X,
        value.Y,
        value.W,
        value.H,
        value.HorzAlign,
        value.VertAlign);

    private static MenuColorValue Color(IW4.Game.Math.Vec4 value) =>
        new(value.A, value.R, value.G, value.B);

    private static MenuTransitionValue Transition(MenuTransition value) => new(
        value.TransitionType,
        value.TargetField,
        value.StartTime,
        value.StartValue,
        value.EndValue,
        value.Time,
        value.EndTriggerType);

    private static T? ValueAt<T>(IReadOnlyList<T> values, int index) =>
        index < values.Count ? values[index] : default;

    internal static IReadOnlyList<T> ReadOnly<T>(IEnumerable<T> values) =>
        values as MenuValueList<T> ?? new MenuValueList<T>(values);
}
