namespace MapConverter.Game.IW4.PC.Rules

open MapConverter.Game.IW3.Rules

module internal Iw4PcSoundRules =
    // The PS3 runtime looks these up by name even when the PC zone has no
    // Sound roots. Reuse the native IW4 list already used by IW3 imports.
    let RuntimeAliases map =
        match map with
        | "mp_xmas_rust" ->
            [| yield! SoundRules.NativeRuntimeAliases()
               yield "phy_pipe_default"
               yield "breathing_hurt" |]
        | _ -> Array.empty
