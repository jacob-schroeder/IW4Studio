namespace MapConverter.Game.IW4.PC.Rules

open IW4.Game.Zone

module internal Iw4PcMapAssetRules =
    let private original kind name = struct (kind, name, name)

    // A LoadedSound can leave the PHYSICAL cursor between words. The PS3
    // loader takes the world layer bytes at that cursor without aligning it.
    // Keep weapons after their sound providers within the deferred group.
    let AfterWorldGeometry kind =
        kind = XAssetType.Sound || kind = XAssetType.Weapon

    // The crate and glow piles are referenced by entities and _global_fx.
    // The map's own FX script also loads Derail's looping snow clouds.
    let StockBindings(map, arctic, urbanModels) =
        let christmas = map = "mp_xmas_rust"
        [| if christmas then
               let rust =
                   [| original XAssetType.XModel "com_plasticcase_green_big_us_dirt"
                      original XAssetType.Fx "misc/glow_stick_glow_pile_orange" |]
               yield struct ("mp_rust.ff", rust)
           if christmas || arctic then
               let derail =
                   [| if christmas then
                          yield original XAssetType.Fx "snow/snow_clouds_mp_derail"
                      for struct (target, model) in Iw4PcFactionRules.ArcticModels() do
                          yield struct (XAssetType.XModel, target, model)
                      for struct (target, material) in Iw4PcFactionRules.ArcticMaterials() do
                          yield struct (XAssetType.Material, target, material)
                      if christmas then
                          for struct (target, model) in Iw4PcFactionRules.UrbanModels(urbanModels) do
                              yield struct (XAssetType.XModel, target, model) |]
               yield struct ("mp_derail.ff", derail)
           if christmas then
               let rangers =
                   [| original XAssetType.XModel "com_plasticcase_rangers"
                      original XAssetType.Material "headicon_rangers"
                      original XAssetType.Material "faction_128_rangers"
                      original XAssetType.Material "faction_128_rangers_fade" |]
               yield struct ("mp_highrise.ff", rangers) |]
