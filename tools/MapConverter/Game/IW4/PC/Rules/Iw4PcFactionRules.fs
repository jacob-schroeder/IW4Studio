namespace MapConverter.Game.IW4.PC.Rules

open System
open System.Collections.Generic
open MapConverter.Game.IW3.Rules

module internal Iw4PcFactionRules =
    // The PS3 TF141/OpFor profile requests the desert mptype names even
    // when an IW4x arena specifies Arctic characters and ghillies.
    let UsesArcticRoster(profile, allies, axis, environment) =
        profile = FactionProfile.Tf141Opfor &&
        allies = "socom_141_arctic" && axis = "opforce_arctic" && environment = "arctic"

    let private arcticModel (name: string) =
        match name with
        | "com_plasticcase_arab" -> "com_plasticcase_ussr"
        | "viewhands_militia" -> "viewhands_arctic_opforce"
        | "head_opforce_arab_d_hat" -> "head_opforce_arctic_d"
        // The Arctic head pool has four variants for the five desert slots.
        | "head_opforce_arab_e" -> "head_opforce_arctic_a"
        | "mp_body_opforce_arab_lmg_a" -> "mp_body_opforce_arctic_lmg"
        | "mp_body_opforce_arab_shotgun_a" -> "mp_body_opforce_arctic_shotgun"
        | "mp_body_opforce_arab_smg_a" -> "mp_body_opforce_arctic_smg"
        | _ when name.StartsWith("mp_body_desert_tf141_", StringComparison.Ordinal) ->
            name.Replace("mp_body_desert_tf141_", "mp_body_tf141_")
        | _ -> name.Replace("_desert", "_arctic").Replace("_arab", "_arctic")

    let ArcticModels() =
        FactionRules.XModelNames(FactionProfile.Tf141Opfor, Array.empty)
        |> Seq.map (fun target -> struct (target, arcticModel target))
        |> Seq.toArray

    // A catalog can select US Army/Airborne before the map loads. Retain the
    // same winter characters under the names requested by that profile.
    let private urbanToArctic (name: string) =
        match name with
        | "viewhands_us_army" -> "viewhands_tf141"
        | "viewhands_russian_airborne" -> "viewhands_arctic_opforce"
        | "mp_body_army_sniper" -> "mp_body_tf141_arctic_sniper"
        | "head_allies_us_army_sniper" -> "head_allies_tf141_arctic_sniper"
        | "viewhands_sniper_us_army" -> "viewhands_sniper_tf141_arctic"
        | "mp_body_us_army_riot" -> "mp_body_riot_tf141_arctic"
        // US head E belongs to the riot class. F is the fifth ordinary head.
        | "head_us_army_e" -> "head_riot_tf141_arctic"
        | "head_us_army_f" -> "head_tf141_arctic_a"
        | "head_airborne_e" -> "head_opforce_arctic_a"
        // Derail has two TF141 assault bodies and one per other class.
        | "mp_body_us_army_assault_c" -> "mp_body_tf141_assault_a"
        | _ when name.StartsWith("mp_body_us_army_", StringComparison.Ordinal) ->
            let body = name.Substring("mp_body_us_army_".Length)
            let variant = if body.StartsWith("assault_", StringComparison.Ordinal) then body else body.Split('_')[0]
            "mp_body_tf141_" + variant
        | _ when name.StartsWith("mp_body_airborne_", StringComparison.Ordinal) ->
            name.Replace("mp_body_airborne_", "mp_body_opforce_arctic_")
        | _ ->
            name.Replace("head_us_army_", "head_tf141_arctic_")
                .Replace("head_airborne_", "head_opforce_arctic_")
                .Replace("_op_airborne", "_op_arctic")
                .Replace("_urban", "_arctic")

    let UrbanModels(names: IReadOnlyList<string>) =
        [| for target in names do
               // The Rangers case comes from Highrise. Derail owns the USSR case.
               if target <> "com_plasticcase_rangers" then
                   yield struct (target, urbanToArctic target) |]

    let ArcticMaterials() =
        [| struct ("headicon_arab", "headicon_ussr")
           struct ("faction_128_arab", "faction_128_ussr")
           struct ("faction_128_arab_fade", "faction_128_ussr_fade") |]
