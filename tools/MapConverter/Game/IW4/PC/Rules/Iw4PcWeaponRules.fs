namespace MapConverter.Game.IW4.PC.Rules

open System
open System.Collections.Generic
open IW4.Game.Assets
open IW4.Game.Assets.XModel

module internal Iw4PcWeaponRules =
    // Seed native-only fields and fixed tables from the matching MP family.
    // The two melee weapons use pistol animation tables, including both hands.
    let TemplateName name =
        match name with
        | "candycane_mp" | "icepick_mp" -> "coltanaconda_mp"
        | "m21snow_mp" -> "m21_mp"
        | _ -> name

    // common_mp wins duplicate weapon names. Stock watchC4 accepts "c4"
    // as well as "c4_mp", but watchC4Detonation only listens for the latter.
    let PackageName(map, name) =
        match map, name with
        | "mp_xmas_rust", "c4_mp" -> "c4"
        | "mp_xmas_rust", "throwingknife_mp" -> "throwingknife_xmas_mp"
        | "mp_xmas_rust", "frag_grenade_mp" -> "frag_grenade_snowball_mp"
        | "mp_xmas_rust", "semtex_mp" -> "semtex_snowball_mp"
        | _ -> name

    // Fit the snow to the body of each PS3 grenade, below its pull ring.
    let Snowballs map =
        if map <> "mp_xmas_rust" then Array.empty
        else [| struct ("frag_grenade_mp", "frag", 1.40f, 0.20f)
                struct ("semtex_mp", "other", 1.54f, -0.10f) |]

    // Stock beginGrenadeTracking and bombSquadWaiter match the exact stock
    // names. Keep their bookkeeping on normal throws. watchForThrowbacks
    // recognizes the frag_ and semtex_ prefixes and handles rethrows itself.
    let private snowballTracking = """
xmasSnowballPullback( weapon )
{
    self endon( "death" );
    self endon( "disconnect" );
    self endon( "spawned_player" );
    for ( ;; )
    {
        self waittillmatch( "grenade_pullback", weapon );
        self thread xmasSnowballThrow( weapon );
    }
}

xmasSnowballThrow( weapon )
{
    self endon( "death" );
    self endon( "disconnect" );
    self endon( "spawned_player" );
    self endon( "offhand_end" );
    self endon( "weapon_change" );
    startTime = getTime();
    self waittill( "grenade_fire", grenade, fired );
    if ( fired != weapon || !isDefined( grenade ) )
        return;

    if ( isSubStr( weapon, "frag_" ) )
    {
        if ( getTime() - startTime > 1000 )
            grenade.isCooked = true;
        outline = "projectile_m67fraggrenade_bombsquad";
    }
    else
        outline = "projectile_semtex_grenade_bombsquad";

    grenade.originalOwner = self;
    grenade thread maps\mp\gametypes\_shellshock::grenade_earthQuake();
    grenade thread maps\mp\gametypes\_weapons::createBombSquadModel( outline, "tag_weapon", level.otherTeam[self.team], self );
}
"""

    // _playerlogic signals player_spawned after the class has been granted.
    // The earlier spawned_player starts stock monitorSemtex on the original
    // loadout. Keep "semtex" in the projectile model name for that listener.
    let EquipmentScript(map, names: ICollection<string>) =
        let present = PackageName(map, "c4_mp")
        let cane = PackageName(map, "throwingknife_mp")
        let hasPresent = names.Contains present
        let hasCane = names.Contains cane
        let snowballs =
            Snowballs map
            |> Array.filter (fun struct (name, _, _, _) -> names.Contains(PackageName(map, name)))
        if map <> "mp_xmas_rust" || not (hasPresent || hasCane || snowballs.Length > 0) then struct ("", "")
        else
            let snowballSwap name offhand =
                let replacement = PackageName(map, name)
                $$"""        if ( player hasWeapon( "{{name}}" ) )
        {
            player xmasOffhand( "{{name}}", "{{replacement}}", "{{offhand}}" );
            player thread xmasSnowballPullback( "{{replacement}}" );
        }"""
            let swaps =
                [ if hasPresent then
                      $$"""        if ( player hasWeapon( "c4_mp" ) )
        {
            player xmasOffhand( "c4_mp", "{{present}}", "other" );
            player thread xmasDetonator();
        }"""
                  if hasCane then
                      $$"""        if ( player hasWeapon( "throwingknife_mp" ) )
            player xmasOffhand( "throwingknife_mp", "{{cane}}", "throwingknife" );"""
                  for struct (name, offhand, _, _) in snowballs do
                      snowballSwap name offhand ]
                |> String.concat "\n"
            let detonator =
                if not hasPresent then ""
                else
                    $$"""
xmasDetonator()
{
    self endon( "death" );
    self endon( "disconnect" );
    self endon( "spawned_player" );
    for ( ;; )
    {
        self waittillmatch( "detonate", "{{present}}" );
        self notify( "detonate", "c4_mp" );
    }
}
"""
            let functions =
                $$"""
xmasEquipmentOnSpawn()
{
    for ( ;; )
    {
        level waittill( "player_spawned", player );
{{swaps}}
    }
}

xmasOffhand( original, replacement, offhandClass )
{
    ammo = self getWeaponAmmoClip( original );
    self takeWeapon( original );
    self SetOffhandPrimaryClass( offhandClass );
    self giveWeapon( replacement );
    self setWeaponAmmoClip( replacement, ammo );
}
{{detonator}}"""
            let tracking = if snowballs.Length = 0 then "" else snowballTracking
            struct ("level thread xmasEquipmentOnSpawn();", functions + tracking)

    // The entity overlay already places the Ice Pick at the third snowman.
    // These origins clear the snowmen's solid brushes and the sloping ground.
    let PickupOrigins map =
        match map with
        | "mp_xmas_rust" ->
            [| struct ("candycane_mp", -108, 284, -224)
               struct ("m21snow_mp", 1552, 1056, -224) |]
        | _ -> Array.empty

    let NormalizeFields(map, name, fields: Dictionary<string, string>, assets: seq<BaseAsset>) =
        // Christmas Rust duplicates sound aliases into the PS3 rumble table.
        // Omit that override to keep the native template's rumble tracks.
        match map, fields.TryGetValue "notetrackSoundMap", fields.TryGetValue "notetrackRumbleMap" with
        | "mp_xmas_rust", (true, sound), (true, rumble) when sound <> "" && sound = rumble ->
            fields.Remove "notetrackRumbleMap" |> ignore
        | _ -> ()

        match map, name with
        | "mp_xmas_rust", "m21snow_mp" ->
            // The ghillie models lack the stock M21's removable attachments.
            // An explicit empty list clears the template's inherited hide tags.
            match fields.TryGetValue "gunModel", fields.TryGetValue "worldModel", fields.TryGetValue "hideTags" with
            | (true, gun), (true, world), (true, tags) ->
                let models =
                    assets
                    |> Seq.choose (function
                        | :? XModelAsset as m when m.Name = gun || m.Name = world -> Some m
                        | _ -> None)
                    |> Seq.toArray
                if models.Length = 2 then
                    let bones = models |> Seq.collect (fun m -> m.BoneNames) |> Seq.map (fun b -> b.Text) |> Set.ofSeq
                    fields["hideTags"] <-
                        tags.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
                        |> Array.filter bones.Contains
                        |> String.concat "\n"
            | _ -> ()
        | "mp_xmas_rust", "throwingknife_mp" ->
            match fields.TryGetValue "locLeft`/diArmUpper" with
            | true, value ->
                fields.Remove "locLeft`/diArmUpper" |> ignore
                fields.TryAdd("locLeftArmUpper", value) |> ignore
            | _ -> ()
            if fields.TryGetValue "projTrailEffect" = (true, "props/throwingknife_`geotrail") then
                fields["projTrailEffect"] <- "props/throwingknife_geotrail"
        | "mp_xmas_rust", "candycane_mp" ->
            // Use the same world model as the IWD's throwable candy cane.
            if fields.TryGetValue "worldModel" = (true, "weapon_colt_anaconda") &&
               fields.TryGetValue "gunModel" = (true, "viewmodel_myers_candy_cane") then
                fields["worldModel"] <- fields["gunModel"]
            // PS3 validates both transitions even with aiming disabled. Pair
            // the supplied Colt ADS-up clip with its stock ADS-down clip.
            if fields.TryGetValue "aimDownSight" = (true, "0") &&
               fields.TryGetValue "adsUpAnim" = (true, "viewmodel_coltanaconda_tac_ADS_up") &&
               fields.TryGetValue "adsDownAnim" = (true, "vm_pxg_axe_ads_down") then
                fields["adsDownAnim"] <- "viewmodel_coltanaconda_tac_ads_down"
        | _ -> ()
