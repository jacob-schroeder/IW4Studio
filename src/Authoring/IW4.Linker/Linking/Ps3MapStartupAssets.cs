namespace IW4.Linker.Linking;

/// <summary>Native PS3 map startup assets for the us_army/opforce_airborne factions.</summary>
public static class Ps3MapStartupAssets
{
    private static readonly string[] Rangers =
    [
        "mp_body_army_sniper",
        "head_allies_us_army_sniper",
        "viewhands_sniper_us_army",
        "mp_body_us_army_lmg",
        "head_us_army_a",
        "head_us_army_b",
        "head_us_army_c",
        "head_us_army_d",
        "head_us_army_f",
        "viewhands_us_army",
        "mp_body_us_army_lmg_b",
        "mp_body_us_army_lmg_c",
        "mp_body_us_army_assault_a",
        "mp_body_us_army_assault_b",
        "mp_body_us_army_assault_c",
        "mp_body_us_army_shotgun",
        "mp_body_us_army_shotgun_b",
        "mp_body_us_army_shotgun_c",
        "mp_body_us_army_smg",
        "mp_body_us_army_smg_b",
        "mp_body_us_army_smg_c",
        "mp_body_us_army_riot",
        "head_us_army_e"
    ];

    private static readonly string[] Airborne =
    [
        "mp_body_airborne_assault_a",
        "head_airborne_a",
        "head_airborne_b",
        "head_airborne_c",
        "head_airborne_d",
        "head_airborne_e",
        "viewhands_russian_airborne",
        "mp_body_airborne_assault_b",
        "mp_body_airborne_assault_c",
        "mp_body_airborne_lmg",
        "mp_body_airborne_lmg_b",
        "mp_body_airborne_lmg_c",
        "mp_body_airborne_shotgun",
        "mp_body_airborne_shotgun_b",
        "mp_body_airborne_shotgun_c",
        "mp_body_airborne_smg",
        "mp_body_airborne_smg_b",
        "mp_body_airborne_smg_c",
        "mp_body_op_airborne_sniper",
        "head_op_airborne_sniper",
        "viewhands_sniper_op_airborne",
        "mp_body_riot_op_airborne",
        "head_riot_op_airborne"
    ];

    private static readonly string[] AlliesGhillie =
    [
        "mp_body_ally_sniper_ghillie_urban",
        "head_allies_sniper_ghillie_urban",
        "viewhands_ghillie_urban"
    ];

    private static readonly string[] AxisGhillie =
    [
        "mp_body_op_sniper_ghillie_urban",
        "head_op_sniper_ghillie_urban"
    ];

    private static readonly string[] CarePackages =
    [
        "com_plasticcase_rangers",
        "com_plasticcase_ussr"
    ];

    public static IReadOnlyList<string> XModelNames { get; } =
        [.. Rangers, .. Airborne, .. AlliesGhillie, .. AxisGhillie, .. CarePackages];

    public static bool IsPlayerPrecacheModel(string name) =>
        Rangers.Contains(name, StringComparer.Ordinal) || AlliesGhillie.Contains(name, StringComparer.Ordinal) ||
        IsAirbornePrecacheModel(name);

    public static bool IsAirbornePrecacheModel(string name) =>
        Airborne.Contains(name, StringComparer.Ordinal) || AxisGhillie.Contains(name, StringComparer.Ordinal);

    public static IReadOnlyList<string> FactionMaterialNames { get; } =
        ["faction_128_rangers", "faction_128_rangers_fade", "faction_128_ussr", "faction_128_ussr_fade"];
}
