using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Material;

namespace IW4.Radiant.Desktop.Materials;

internal sealed record MaterialSource(
    string Name,
    string ImagePath,
    bool IsSky,
    MaterialSamplerState SamplerState)
{
    internal const string BuiltInWhiteImage = "$white";
    internal string? SourceDirectory { get; init; }
    internal string? Cod4SourcePath { get; init; }
    internal IReadOnlyList<Cod4TextureBinding> Cod4Textures { get; init; } = [];
    internal IReadOnlyList<Cod4ConstantBinding> Cod4Constants { get; init; } = [];
    internal string? Cod4StoredName { get; init; }
    internal Cod4RawSettings? Cod4Settings { get; init; }
    internal string? IwdPath { get; init; }
    internal (string Root, string Name)? SourceImage { get; init; }
    internal bool UsesBuiltInWhiteImage { get; init; }
    internal bool UsesBuiltInToolArtwork => IsEditorOnlyMaterial(Name, this) &&
        SourceImage is null && IwdPath is null && !File.Exists(ImagePath);
    internal bool HasPreviewImage => UsesBuiltInWhiteImage || UsesBuiltInToolArtwork ||
        SourceImage is not null || IwdPath is not null || File.Exists(ImagePath);
    internal bool PreviewDefinitionAvailable { get; init; } = true;
    internal string? CatalogIssue { get; init; }
    internal string TechniqueSet { get; init; } = "";
    internal MaterialSource? GameMaterial { get; init; }
    internal Vector3 ColorTint { get; init; } = Vector3.One;
    internal MaterialSource? NormalMap { get; init; }
    internal MaterialSource? SpecularMap { get; init; }
    internal MaterialSource? DetailMap { get; init; }
    internal MaterialSource? WaterFallback { get; init; }
    internal Vector2 DetailScale { get; init; } = Vector2.One;
    internal string TechniqueSetBasename => Path.GetFileName(TechniqueSet);
    internal bool IsEditorOnly { get; init; }
    internal bool IsBuiltInTool => ClipBrushMaterial.IsCollisionOnly(Name) || CaulkMaterial.IsCaulk(Name) ||
        Name is "trigger" or "volume" || SpatialBrushMaterial.IsSpatial(Name);

    // Exact stock names only. A shared prefix alone does not make a custom material a tool.
    internal static IEnumerable<string> StockToolNames => StockTools;
    private static readonly HashSet<string> StockTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "bcs", "caulk", "caulk_shadow", "clip", "clip_ai", "clip_foliage",
        "clip_full", "clip_magic_jeepride", "clip_metal", "clip_missile",
        "clip_nosight", "clip_nosight_dirt",
        "clip_nosight_for_bridge_on_jeepride_fire_clip", "clip_nosight_metal",
        "clip_nosight_nothing", "clip_nosight_novehicle", "clip_nosight_rock",
        "clip_player", "clip_shot_block", "clip_snow", "clip_vehicle", "clip_water",
        "clip_water_player", "clip_weap", "clip_weap_glass", "hint", "ladder",
        "light_portal", "lightgrid_sky", "lightgrid_volume", "mantle_on", "mantle_over",
        "nodraw", "nodraw_decal", "nodraw_glass", "nodraw_notsolid", "nosight_noclip",
        "origin", "portal", "portal_debug_solid", "portal_debug_trans", "portal_nodraw",
        "return_ai_trigger", "return_spawner_trigger", "skip", "spawner_trigger",
        "trigger", "trigger_damage", "trigger_hint", "trigger_vision", "vehicle_trigger",
        "vehiclegate", "aitrig", "ambient", "auto_adjust", "autosave", "escort",
        "flag", "fog", "friendly_respawn", "goal_volume", "indoor_outdoor", "kill",
        "mine", "mortar_off", "mortar_on", "physics_geometry", "region",
        "smoothing_hard", "smoothing_smooth", "smoothing_smooth_other", "smoke",
        "stopspawn", "traverse", "unlock", "volume", "zfaux_wall"
    };

    internal static bool IsStockTool(string name) => StockTools.Contains(name);

    internal static string ToolLabel(string name)
    {
        if (!IsStockTool(name)) return name;
        if (name.StartsWith("clip_", StringComparison.OrdinalIgnoreCase))
            return string.Join(' ', name[5..].Split('_').Select(TitleWord)) + " Clip";
        return string.Join(' ', name.Split('_').Select(TitleWord));

        static string TitleWord(string word) => word.ToLowerInvariant() switch
        {
            "ai" => "AI", "aitrig" => "AI Trigger", "bcs" => "BCS", "lightgrid" => "Light Grid",
            "nodraw" => "No Draw", "notsolid" => "Not Solid", "nosight" => "No Sight",
            "noclip" => "No Clip", "novehicle" => "No Vehicle", "weap" => "Weapon",
            "jeepride" => "Jeep Ride", _ => char.ToUpperInvariant(word[0]) + word[1..]
        };
    }

    internal static bool IsEditorOnlyMaterial(string name, MaterialSource? source)
    {
        if (ClipBrushMaterial.IsCollisionOnly(name) || CaulkMaterial.IsCaulk(name) || SpatialBrushMaterial.IsSpatial(name)) return true;
        source = source?.GameMaterial ?? source;
        if (source is { TechniqueSet.Length: > 0 })
        {
            if (source.Cod4SourcePath is not null) return source.IsEditorOnly;
            if (!source.TechniqueSetBasename.Equals("tools", StringComparison.OrdinalIgnoreCase)) return false;
        }

        // Exact stock helper names are needed when a map references a built-in
        // surface without an available material definition. Other names remain
        // renderable until their actual definition establishes otherwise.
        return IsStockTool(name);
    }
    internal bool UsesVertexColor => TechniqueSetBasename.StartsWith("wc_", StringComparison.Ordinal);
    internal MaterialWater? Water { get; init; }
    internal OceanWaveSettings? Ocean { get; init; }
    internal string OceanFoamImagePath { get; init; } = "";
    internal MaterialSource? CreateAuthoredWater(WaterMaterialDefinition definition)
    {
        if (Water is not { } water) return null;
        return new MaterialSource(definition.Name, this.ImagePath, this.IsSky, this.SamplerState)
        {
            WaterFallback = this.WaterFallback,
            TechniqueSet = this.TechniqueSet,
            Water = WaterMaterialAuthoring.CreateWater(water, definition),
            Ocean = definition.Ocean,
            OceanFoamImagePath = this.OceanFoamImagePath,
            WaterColor = new Vector4(definition.Red, definition.Green, definition.Blue, this.WaterColor.W),
            EnvMapParms = new Vector4(definition.FresnelMinimum, definition.FresnelMaximum,
                definition.FresnelExponent, this.EnvMapParms.W),
            Surface = this.Surface,
            GameFlags = this.GameFlags,
            SurfaceTypeBits = this.SurfaceTypeBits
        };
    }

    internal bool IsWater => Water is not null;
    internal Vector4 WaterColor { get; init; }
    internal Vector4 EnvMapParms { get; init; }
    internal MaterialSurfaceState Surface { get; init; } = MaterialSurfaceState.Opaque;
    internal MaterialGameFlags GameFlags { get; init; }
    internal MaterialSurfaceTypeBits SurfaceTypeBits { get; init; }

    internal CollisionSurfaceFlags GetCollisionSurfaceFlags()
    {
        var flags = (GameFlags & MaterialGameFlags.NoMarks) != 0
            ? CollisionSurfaceFlags.NoMarks
            : CollisionSurfaceFlags.None;
        if (IsWater)
            flags |= CollisionSurfaceFlags.NoDlight | CollisionSurfaceFlags.NoCastShadow;

        uint bits = (uint)SurfaceTypeBits;
        if (bits == 0) return flags;
        int type = BitOperations.TrailingZeroCount(bits) + 1;
        if (!BitOperations.IsPow2(bits) || type >= (int)MaterialSurfaceType.Count)
            throw new NotSupportedException($"Material '{Name}' has no single supported collision surface type.");
        return flags | (CollisionSurfaceFlags)(type << 20);
    }

    // Direct mp_highrise.ff readback: both w/_default_water and
    // wc/armada_water use DETAIL|WATER and the same native surface flags.
    internal int GetCollisionContents() => IsWater ? 0x08000020 : 1;
}
