using IW4.Formats.SourceFormat.Menu;
using IW4.Game.Assets.Menu;
using IW4.Game.Pointers;
using IW4.Studio.Documents.MenuEditing.Behavior;

namespace IW4.Studio.Documents.MenuEditing;

// Compare editable values through the snapshot projection, but walk behavior
// directly. Importing into the editor cuts cycles and assigns fresh identities.
internal sealed class MenuDefinitionComparison
{
    private readonly MenuExpressionComparison _expressions;
    private readonly HashSet<(MenuEventHandlerSet, MenuEventHandlerSet)> _events = [];
    private readonly HashSet<(ItemKeyHandler, ItemKeyHandler)> _keys = [];

    private MenuDefinitionComparison(MenuDefAsset left, MenuDefAsset right) =>
        _expressions = new MenuExpressionComparison(left, right);

    internal static bool SameMenu(MenuDefAsset left, MenuDefAsset right) =>
        ReferenceEquals(left, right) ||
        left.ItemCount == right.ItemCount &&
        left.Items.Count == right.Items.Count &&
        (left.ItemCount == left.Items.Count || left.ItemsPointer.Raw == right.ItemsPointer.Raw) &&
        MenuSnapshotFactory.Settings(left) == MenuSnapshotFactory.Settings(right) &&
        MenuSnapshotFactory.Window(left.Window) == MenuSnapshotFactory.Window(right.Window) &&
        new MenuDefinitionComparison(left, right).SameContents(left, right);

    private bool SameContents(MenuDefAsset left, MenuDefAsset right) =>
        (left.ExpressionDataValue is not null || left.ExpressionData.Raw == right.ExpressionData.Raw) &&
        _expressions.SameDefinitions() &&
        SameStatement(left.VisibleStatement, right.VisibleStatement, left.VisibleExpression, right.VisibleExpression) &&
        SameStatement(left.RectXStatement, right.RectXStatement, left.RectXExpression, right.RectXExpression) &&
        SameStatement(left.RectYStatement, right.RectYStatement, left.RectYExpression, right.RectYExpression) &&
        SameStatement(left.RectWStatement, right.RectWStatement, left.RectWExpression, right.RectWExpression) &&
        SameStatement(left.RectHStatement, right.RectHStatement, left.RectHExpression, right.RectHExpression) &&
        SameEvents(left.OnOpenSet, right.OnOpenSet, left.OnOpen, right.OnOpen) &&
        SameEvents(left.OnCloseRequestSet, right.OnCloseRequestSet, left.OnCloseRequest, right.OnCloseRequest) &&
        SameEvents(left.OnCloseSet, right.OnCloseSet, left.OnClose, right.OnClose) &&
        SameEvents(left.OnEscSet, right.OnEscSet, left.OnEsc, right.OnEsc) &&
        SameKeys(left.ExecKeyHandler, right.ExecKeyHandler, left.ExecKeys, right.ExecKeys) &&
        AssetSequenceComparison.SequenceEqual(left.Items, right.Items, SameItem);

    private bool SameItem(ItemDefReference first, ItemDefReference second)
    {
        if (first.Index != second.Index)
            return false;
        if (first.Item is not { } left || second.Item is not { } right)
            return first.Item is null && second.Item is null && first.Pointer.Raw == second.Pointer.Raw;

        MenuItemValue value = MenuSnapshotFactory.ItemValue(left);
        if (value != MenuSnapshotFactory.ItemValue(right))
            return false;
        if (value.Payload is MenuNoItemPayloadValue && !SameEmptyPayload(left.TypeData, right.TypeData))
            return false;

        return left.FxLetterTime == right.FxLetterTime &&
            left.FxDecayStartTime == right.FxDecayStartTime &&
            left.FxDecayDuration == right.FxDecayDuration &&
            SameEvents(left.MouseEnterTextSet, right.MouseEnterTextSet, left.MouseEnterText, right.MouseEnterText) &&
            SameEvents(left.MouseExitTextSet, right.MouseExitTextSet, left.MouseExitText, right.MouseExitText) &&
            SameEvents(left.MouseEnterSet, right.MouseEnterSet, left.MouseEnter, right.MouseEnter) &&
            SameEvents(left.MouseExitSet, right.MouseExitSet, left.MouseExit, right.MouseExit) &&
            SameEvents(left.ActionSet, right.ActionSet, left.Action, right.Action) &&
            SameEvents(left.AcceptSet, right.AcceptSet, left.Accept, right.Accept) &&
            SameEvents(left.OnFocusSet, right.OnFocusSet, left.OnFocus, right.OnFocus) &&
            SameEvents(left.LeaveFocusSet, right.LeaveFocusSet, left.LeaveFocus, right.LeaveFocus) &&
            SameEvents(left.ListBox?.DoubleClickSet, right.ListBox?.DoubleClickSet,
                left.ListBox?.DoubleClick ?? default, right.ListBox?.DoubleClick ?? default) &&
            SameKeys(left.OnKeyHandler, right.OnKeyHandler, left.OnKey, right.OnKey) &&
            SameStatement(left.VisibleStatement, right.VisibleStatement, left.VisibleExpression, right.VisibleExpression) &&
            SameStatement(left.DisabledStatement, right.DisabledStatement, left.DisabledExpression, right.DisabledExpression) &&
            SameStatement(left.TextStatement, right.TextStatement, left.TextExpression, right.TextExpression) &&
            SameStatement(left.MaterialStatement, right.MaterialStatement, left.MaterialExpression, right.MaterialExpression) &&
            left.FloatExpressionCount == right.FloatExpressionCount &&
            (left.FloatExpressionCount == left.LoadedFloatExpressions.Count ||
                left.FloatExpressions.Raw == right.FloatExpressions.Raw) &&
            AssetSequenceComparison.SequenceEqual(left.LoadedFloatExpressions, right.LoadedFloatExpressions, SameFloat);
    }

    // The editor projects every unresolved payload as "none". The linker
    // still needs the selected union arm and its original word.
    private static bool SameEmptyPayload(ItemDefData left, ItemDefData right) => left switch
    {
        EditFieldItemDefData a => right is EditFieldItemDefData b && a.EditFieldPointer.Raw == b.EditFieldPointer.Raw,
        ListBoxItemDefData a => right is ListBoxItemDefData b && a.ListBoxPointer.Raw == b.ListBoxPointer.Raw,
        MultiItemDefData a => right is MultiItemDefData b && a.MultiPointer.Raw == b.MultiPointer.Raw,
        DvarEnumItemDefData a => right is DvarEnumItemDefData b && a.DvarEnumNamePointer.Raw == b.DvarEnumNamePointer.Raw,
        NewsTickerItemDefData a => right is NewsTickerItemDefData b && a.NewsTickerPointer.Raw == b.NewsTickerPointer.Raw,
        TextScrollItemDefData a => right is TextScrollItemDefData b && a.TextScrollPointer.Raw == b.TextScrollPointer.Raw,
        NoItemDefData a => right is NoItemDefData b && a.Reserved == b.Reserved,
        null => false
    };

    private bool SameFloat(ItemFloatExpression left, ItemFloatExpression right) =>
        left.Target == right.Target &&
        SameStatement(left.Statement, right.Statement, left.Expression, right.Expression);

    // Resolved objects are compared by content. Only an unresolved reference
    // needs the original serialized value to distinguish it from an absent one.
    private bool SameStatement(Statement? left, Statement? right, XPointer<Statement> a, XPointer<Statement> b) =>
        left is not null && right is not null
            ? _expressions.SameStatement(left, right)
            : left is null && right is null && a.Raw == b.Raw;

    private bool SameKeys(
        ItemKeyHandler? left, ItemKeyHandler? right,
        XPointer<ItemKeyHandler> a, XPointer<ItemKeyHandler> b)
    {
        while (left is not null && right is not null)
        {
            if (!_keys.Add((left, right)))
                return true;
            if (left.Key != right.Key || !SameEvents(left.ActionSet, right.ActionSet, left.Action, right.Action))
                return false;
            a = left.Next;
            b = right.Next;
            left = left.NextHandler;
            right = right.NextHandler;
        }
        return left is null && right is null && a.Raw == b.Raw;
    }

    private bool SameEvents(
        MenuEventHandlerSet? left, MenuEventHandlerSet? right,
        XPointer<MenuEventHandlerSet> a, XPointer<MenuEventHandlerSet> b)
    {
        if (left is null || right is null)
            return left is null && right is null && a.Raw == b.Raw;
        return !_events.Add((left, right)) ||
            left.EventHandlerCount == right.EventHandlerCount &&
            (left.EventHandlerCount == left.Handlers.Count || left.EventHandlers.Raw == right.EventHandlers.Raw) &&
            AssetSequenceComparison.SequenceEqual(left.Handlers, right.Handlers, SameHandler);
    }

    private bool SameHandler(MenuEventHandlerReference first, MenuEventHandlerReference second)
    {
        if (first.Index != second.Index)
            return false;
        if (first.Handler is not { } left || second.Handler is not { } right)
            return first.Handler is null && second.Handler is null && first.Pointer.Raw == second.Pointer.Raw;
        if (left.EventType != right.EventType)
            return false;

        return left.EventType switch
        {
            MenuEventHandlerType.UnconditionalScript =>
                left.UnconditionalScript == right.UnconditionalScript &&
                (left.UnconditionalScript is not null || SameRawEvent(left, right)),
            MenuEventHandlerType.ConditionalScript => SameConditional(left, right),
            MenuEventHandlerType.ElseScript =>
                SameEvents(left.ElseScriptSet, right.ElseScriptSet,
                    left.EventData.ElseScript?.EventHandlerSetPointer ?? default,
                    right.EventData.ElseScript?.EventHandlerSetPointer ?? default),
            MenuEventHandlerType.SetLocalVarBool or MenuEventHandlerType.SetLocalVarInt or
            MenuEventHandlerType.SetLocalVarFloat or MenuEventHandlerType.SetLocalVarString =>
                SameSetLocal(left, right),
            _ => SameRawEvent(left, right)
        };
    }

    private bool SameConditional(MenuEventHandler left, MenuEventHandler right)
    {
        if (left.ConditionalScript is not { } a || right.ConditionalScript is not { } b)
            return left.ConditionalScript is null && right.ConditionalScript is null && SameRawEvent(left, right);

        return SameStatement(a.EventStatement, b.EventStatement, a.EventExpression, b.EventExpression) &&
            SameEvents(a.EventHandlers, b.EventHandlers, a.EventHandlerSet, b.EventHandlerSet);
    }

    private bool SameSetLocal(MenuEventHandler left, MenuEventHandler right)
    {
        if (left.SetLocalVarData is not { } a || right.SetLocalVarData is not { } b)
            return left.SetLocalVarData is null && right.SetLocalVarData is null && SameRawEvent(left, right);

        return a.LocalVarNameString == b.LocalVarNameString &&
            (a.LocalVarNameString is not null || a.LocalVarName.Raw == b.LocalVarName.Raw) &&
            SameStatement(a.ExpressionStatement, b.ExpressionStatement, a.Expression, b.Expression);
    }

    private static bool SameRawEvent(MenuEventHandler left, MenuEventHandler right) =>
        MenuItemBehaviorCodec.ReadEventDataPointer(left.EventData).Raw ==
            MenuItemBehaviorCodec.ReadEventDataPointer(right.EventData).Raw &&
        left.Pad05 == right.Pad05 && left.Pad06 == right.Pad06 && left.Pad07 == right.Pad07;
}
