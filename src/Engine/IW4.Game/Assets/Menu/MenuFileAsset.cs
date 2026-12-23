using IW4.Game.Pointers;
using IW4.Game.Zone;

namespace IW4.Game.Assets.Menu;

public sealed class MenuFileAsset : BaseAsset
{
    public const int SerializedSize = 12;

    public override XAssetType SerializedAssetType => XAssetType.MenuFile;
    public XString NamePointer { get; init; }
    public string? Name { get; init; }
    public override string? SerializedAssetName => Name;
    public int MenuCount { get; init; }
    public XPointer<XPointer<MenuDefAsset>[]> MenusPointer { get; init; }

    // DB_AddXAsset may resolve a menu reference to an existing canonical entry.
    public IReadOnlyList<MenuDefReference> Menus { get; init; } = [];
}
