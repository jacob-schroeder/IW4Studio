using IW4.Game.Zone;

namespace IW4.Formats.D3dbsp;

public static class D3dbspAssetTypeFacts
{
    private const string Extension = ".d3dbsp";
    // One multiplayer D3DBSP (version 22) supplies this whole group. Each asset uses the same owned .d3dbsp name.
    public static IReadOnlyList<XAssetType> MultiplayerTypes { get; } = Array.AsReadOnly<XAssetType>(
        [XAssetType.ColMapMp, XAssetType.ComMap, XAssetType.GameMapMp,
         XAssetType.MapEnts, XAssetType.FxMap, XAssetType.GfxMap]);

    public static bool IsMultiplayerType(XAssetType assetType) => MultiplayerTypes.Contains(assetType);
    public static bool IsMapGroupType(XAssetType assetType) =>
        IsMultiplayerType(assetType) || assetType is XAssetType.ColMapSp or XAssetType.GameMapSp;
    public static bool IsD3dbspName(string? name) => name?.IndexOf(Extension, StringComparison.OrdinalIgnoreCase) >= 0;
    public static bool IsOwnedD3dbspGroupName(string? name) =>
        IsD3dbspName(name) && name![0] != ',' && name.IndexOf('\0') < 0;
    public static bool IsOwnedD3dbspName(string? name) =>
        IsOwnedD3dbspGroupName(name) && name!.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
}
