namespace IW4.Radiant.Desktop.Materials;

internal static class ClipBrushMaterial
{
    internal const string PlayerClip = "clip_player";
    internal const string WeaponClip = "clip_weap";
    internal const string Ladder = "ladder";
    internal const string MantleOver = "mantle_over";
    internal const string MantleOn = "mantle_on";

    // Native PS3 clip_player detail brushes: PLAYERCLIP|DETAIL and
    // NOMARKS|NODRAW|NONSOLID|NOCASTSHADOW, without shot or solid contents.
    internal const int Contents = 0x08010000;
    internal const int SurfaceFlags = 0x000440A0;
    // PS3 converted-map readback of clip_weap material and detail brush rows.
    internal const int WeaponBaseContents = 0x000020C0;
    internal const int WeaponContents = 0x080020C0;
    internal const int WeaponSurfaceFlags = 0x000441A0;
    // Native PS3 Highrise placed ladder brushes use this complete surface
    // profile together with PLAYERCLIP|DETAIL contents.
    internal const int LadderSurfaceFlags = 0x000440B8;

    internal static bool IsPlayerClip(string materialName) =>
        materialName.Equals(PlayerClip, StringComparison.Ordinal);

    internal static bool IsWeaponClip(string materialName) =>
        materialName.Equals(WeaponClip, StringComparison.Ordinal);

    internal static bool IsLadder(string materialName) =>
        materialName.Equals(Ladder, StringComparison.Ordinal);

    internal static bool IsMantle(string materialName) => materialName is MantleOver or MantleOn;

    internal static bool IsCollisionOnly(string materialName) =>
        IsPlayerClip(materialName) || IsWeaponClip(materialName) || IsLadder(materialName) || IsMantle(materialName);
}
