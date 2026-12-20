namespace MapConverter.Game.IW4.PC.Rules

open System
open System.IO
open IW4.Game.Assets
open IW4.Game.Assets.Image
open IW4.Game.Assets.Material
open IW4.Game.Assets.TechniqueSet
open MapConverter.Game.IW3.Rules

module internal Iw4PcMaterialRules =
    // PC inserts ten instanced light variants after LitInstancedSunDfog and ends with a debug slot.
    let StateEntries(source: ReadOnlySpan<byte>, states: GfxStateBits[]) =
        let entries = Array.zeroCreate<MaterialStateBitsEntry> MaterialAsset.TechniqueSlotCount
        for slot = 0 to entries.Length - 1 do
            let pc = if slot <= int MaterialTechniqueType.LitInstancedSunDfog then slot else slot + 10
            entries[slot] <- MaterialStateBitsEntry(source[pc])

        // Some IW4x effects coalesce unlit and emissive states but retain the
        // three-row indices. Only repair the known two-row wireframe layout.
        let wire = int MaterialTechniqueType.WireframeSolid
        let emissive = int MaterialTechniqueType.Emissive
        let last = int MaterialTechniqueType.EmissiveShadowDfog
        if states.Length = 2 && entries[wire].StateBitsIndex = 2uy &&
           entries[int MaterialTechniqueType.Unlit].StateBitsIndex = 0uy &&
           (entries[emissive..last] |> Array.forall (fun entry -> entry.StateBitsIndex = 1uy)) &&
           states[1].LoadBits.Count = 2 && states[1].LoadBits[0] = 0x88128812u &&
           states[1].LoadBits[1] = 0xe49e492cu then
            for slot in emissive .. last do entries[slot] <- MaterialStateBitsEntry(0uy)
            entries[wire] <- MaterialStateBitsEntry(1uy)
        entries

    let StateFlags(value: byte) =
        // PC ambient would enable front-face culling on PS3.
        LanguagePrimitives.EnumOfValue<byte, MaterialStateFlags>(value &&& 0xfduy)

    let CameraRegion(value: byte, flags: MaterialGameFlags) =
        match value with
        | 4uy -> GfxCameraRegionType.None
        | 0uy when flags.HasFlag(MaterialGameFlags.HasLightmap) -> GfxCameraRegionType.LightMapOpaque
        | _ -> LanguagePrimitives.EnumOfValue<byte, GfxCameraRegionType> value

    // PC sets become external references until the native programs are resolved.
    // The PS3 loader writes second-pass IDs through the pointer at Material + 0x90.
    let RuntimeStateIds(set: MaterialTechniqueSetAsset) =
        if isNull set then Array.empty else Array.zeroCreate<uint16> MaterialAsset.TechniqueSlotCount

    // Both sleighs share the lit material. Give only the standalone model the
    // map's opaque, fogged unlit pass, with the original sleigh color map.
    let ApplyModelOverride(zone, model, materials: MaterialAsset[], definitions: ResizeArray<BaseAsset>) =
        if zone = "mp_xmas_rust" && model = "h1_mp_crash_snow_xmas_sleigh_01_dlc" &&
           materials.Length = 1 && not (isNull materials[0]) &&
           materials[0].Info.Name = "mc/mtl_h1_mp_crash_snow_xmas_sleigh_01_dlc" then
            let source = materials[0]
            let donor =
                definitions |> Seq.tryPick (function
                    | :? MaterialAsset as m when m.Info.Name = "mc/mtl_light_sticks_orange_on" &&
                                                  not (isNull m.TechniqueSet) &&
                                                  m.TechniqueSet.Name = "mc_unlit_replace_lin_nocast" -> Some m
                    | _ -> None)
            let diffuse = source.Textures |> Seq.tryFind (fun t -> t.Semantic = TextureSemantic.ColorMap)
            match donor, diffuse with
            | Some unlit, Some color when not (isNull color.Image) ->
                let variant = MaterialAsset(
                    Info = MaterialInfo(
                        Name = "mc/mtl_xmas_rust_sleigh_unlit", GameFlags = unlit.Info.GameFlags,
                        SortKey = unlit.Info.SortKey, SurfaceTypeBits = source.Info.SurfaceTypeBits,
                        TextureAtlasRowCount = source.Info.TextureAtlasRowCount,
                        TextureAtlasColumnCount = source.Info.TextureAtlasColumnCount),
                    TechniqueSet = unlit.TechniqueSet, StateBitsEntries = unlit.StateBitsEntries,
                    StateFlags = unlit.StateFlags, CameraRegion = unlit.CameraRegion,
                    StateBitsCount = unlit.StateBitsCount, StateBits = unlit.StateBits,
                    RuntimeTechniqueSlotStateBits = RuntimeStateIds(unlit.TechniqueSet),
                    TextureCount = 1uy, Textures = [| color |],
                    ConstantCount = unlit.ConstantCount, Constants = unlit.Constants)
                definitions.Add variant
                materials[0] <- variant
            | _ -> raise (InvalidDataException($"Missing opaque unlit material or color map for '{model}'."))

    let TechniqueNames(source: string) =
        [| yield source
           if source = "iw3/mc_unlit_alphatest" || source = "iw3/mc_unlit_nofog" then
               yield "m_unlit_replace_lin_nocast"
               yield "m_unlit_replace_lin"
           if source = "distortion_scale" then yield "distortion_scale_zfeather"
           if source.StartsWith("mc_", StringComparison.Ordinal) || source.StartsWith("wc_", StringComparison.Ordinal) then
               let name = if source.EndsWith(".3x", StringComparison.Ordinal) then source[..source.Length - 4] else source
               let name = name.Replace("_hsm_", "_sm_", StringComparison.Ordinal)
               let plain = name.Remove(1, 1)
               yield name
               // Keep the PC vertex-color stream when the stock sf0 variant accepts the material.
               yield name.Replace("s0", "sf0", StringComparison.Ordinal)
               yield plain
               yield plain.Replace("s0", "sf0", StringComparison.Ordinal)
               if plain.EndsWith("_nocast", StringComparison.Ordinal) then yield plain[..plain.Length - 8]
               if plain = "m_l_t0c0n0s0" || plain = "m_l_t0c0n0s0o0" then
                   yield "mc_l_sm_t0c0n0sf0"
                   yield "m_l_sm_t0c0n0s0" |]
        |> Array.distinct

    // PS3 may expose instanced variants where the PC set only supplied the
    // corresponding ordinary lit states. Keep any explicit instanced state.
    let private stateEntry (material: MaterialAsset) (slot: MaterialTechniqueSlot) =
        let entry = material.StateBitsEntries[slot.Index]
        if entry.StateBitsIndex = Byte.MaxValue && not (isNull slot.Technique) &&
           slot.Type >= MaterialTechniqueType.LitInstanced && slot.Type <= MaterialTechniqueType.LitInstancedSunDfog then
            material.StateBitsEntries[slot.Index - int MaterialTechniqueType.LitInstanced + int MaterialTechniqueType.Lit]
        else entry

    // Native material lookups walk by hash without a count bound. Check all
    // passes, including those outside the material's normal draw path.
    let private hasInput (material: MaterialAsset) (arg: MaterialShaderArgumentAsset) =
        match arg.Type with
        | MaterialShaderArgumentType.MaterialVertexConst
        | MaterialShaderArgumentType.MaterialPixelConst ->
            material.Constants |> Seq.exists (fun c -> c.NameHash = arg.MaterialNameHash)
        | MaterialShaderArgumentType.MaterialPixelSampler ->
            material.Textures |> Seq.exists (fun t -> t.NameHash = arg.MaterialNameHash && not (isNull t.Image))
        | MaterialShaderArgumentType.LiteralVertexConst
        | MaterialShaderArgumentType.LiteralPixelConst -> arg.LiteralConstant.HasValue
        | MaterialShaderArgumentType.CodePixelSampler -> arg.CodeTextureSource < MaterialTextureSource.Count
        | MaterialShaderArgumentType.CodeVertexConst
        | MaterialShaderArgumentType.CodePixelConst ->
            let code = arg.CodeConstant
            code.Source < MaterialConstantSource.TotalCount && code.RowCount > 0uy &&
            int code.FirstRow + int code.RowCount <= 4
        | _ -> false

    let private passIssue material (pass: MaterialPassAsset) =
        if isNull pass.VertexDeclaration || isNull pass.VertexShader || isNull pass.PixelShader then
            Some "missing vertex declaration or shader"
        elif pass.Args.Count <> int pass.PerPrimArgCount + int pass.PerObjArgCount + int pass.StableArgCount then
            Some "incomplete shader argument table"
        elif byte pass.CustomSamplerFlags &&& 0xf8uy <> 0uy then
            Some "unknown custom sampler flags"
        else
            pass.Args |> Seq.tryPick (fun arg ->
                if hasInput material arg then None
                else Some $"unbound {arg.Type} 0x{arg.ArgumentRaw:X8} at register {arg.Dest}")

    let private bindingIssue (native: MaterialTechniqueSetAsset) (material: MaterialAsset) =
        if native.WorldVertexFormat <> material.TechniqueSet.WorldVertexFormat then Some "vertex layout differs"
        elif native.TechniqueSlots.Count <> MaterialAsset.TechniqueSlotCount ||
             (native.TechniqueSlots |> Seq.forall (fun slot -> isNull slot.Technique)) then
            Some "incomplete PS3 technique set"
        else
            native.TechniqueSlots |> Seq.tryPick (fun slot ->
                let technique = slot.Technique
                if isNull technique then None
                else
                    let first = int (stateEntry material slot).StateBitsIndex
                    let count = int technique.PassCount
                    if count < 1 || count > 2 || technique.Passes.Count <> count then
                        Some $"invalid pass table in {slot.Type}"
                    elif first + count > material.StateBits.Count ||
                         (count = 2 && material.RuntimeTechniqueSlotStateBits.Count <> MaterialAsset.TechniqueSlotCount) then
                        Some $"missing pass state in {slot.Type}"
                    else
                        technique.Passes |> Seq.tryPick (passIssue material)
                        |> Option.map (fun reason -> $"{slot.Type} - {reason}"))

    let SelectTechnique(source: string, materials: MaterialAsset[], candidates: MaterialTechniqueSetAsset[]) =
        let rejected = ResizeArray<string>()
        let compatible (native: MaterialTechniqueSetAsset) =
            let issue = materials |> Array.tryPick (fun material ->
                bindingIssue native material
                |> Option.map (fun reason -> $"'{native.Name}' for '{material.Info.Name}' - {reason}"))
            match issue with
            | None -> true
            | Some reason ->
                rejected.Add(reason)
                false
        match candidates |> Array.tryFind compatible with
        | Some native -> native
        | None ->
            let reason = if rejected.Count = 0 then "no native provider" else String.Join(", ", rejected)
            raise (InvalidDataException($"No compatible PS3 technique for '{source}' - {reason}."))

    let BindTechnique(material: MaterialAsset, target: MaterialTechniqueSetAsset, native: MaterialTechniqueSetAsset) =
        let entries = material.StateBitsEntries |> Seq.toArray
        for slot in native.TechniqueSlots do entries[slot.Index] <- stateEntry material slot
        MaterialRules.WithTechniqueSetStateEntriesAndStates(material, target, entries, material.StateBits)
