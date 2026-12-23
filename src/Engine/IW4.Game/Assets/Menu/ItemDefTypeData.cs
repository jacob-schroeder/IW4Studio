namespace IW4.Game.Assets.Menu;

public static class ItemDefTypeData
{
    public static bool UsesEditField(ItemDefType type) => type is
        ItemDefType.Text or
        ItemDefType.EditField or
        ItemDefType.NumericField or
        ItemDefType.Slider or
        ItemDefType.YesNo or
        ItemDefType.Bind or
        ItemDefType.Validation or
        ItemDefType.DecimalField or
        ItemDefType.UpDown or
        ItemDefType.EmailField or
        ItemDefType.PassWordField;

    public static bool UsesPointer(ItemDefType type) =>
        UsesEditField(type) || type is
            ItemDefType.ListBox or
            ItemDefType.Multi or
            ItemDefType.DvarEnum or
            ItemDefType.NewsTicker or
            ItemDefType.TextScroll;
}
