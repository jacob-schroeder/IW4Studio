using System.Numerics;
using System.Text;
using IW4.Formats.SourceFormat.Material;
using IW4.Formats.SourceFormat.Physics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.FxMap;
using IW4.Game.Assets.GameMap;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.TechniqueSet;
using IW4.Formats.D3dbsp;
using IW4.Unlinker.D3dbsp;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Rendering;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.MapSource.Parsing;

namespace IW4.Radiant.Desktop.Compilation;

internal static class MapCompiler
{
    // Brush-backed trigger_* entities use the source trigger tool material.
    // The PS3 converted-map readback retains SOLID and NODRAW|NOCASTSHADOW.
    internal const string TriggerMaterial = "trigger";
    internal const string VolumeMaterial = "volume";
    private const int TriggerSurfaceFlags = 0x00040080;

    internal static IReadOnlyList<string> TeamSpawns { get; } =
        ["mp_tdm_spawn", "mp_tdm_spawn_allies_start", "mp_tdm_spawn_axis_start"];

    internal static void ValidateNavigableSource(MapDocument document)
    {
        for (int entityIndex = 0; entityIndex < document.Entities.Count; entityIndex++)
        {
            MapEntity entity = document.Entities[entityIndex];
            for (int brushIndex = 0; brushIndex < entity.Brushes.Count; brushIndex++)
            {
                try
                {
                    MapBrush brush = entity.Brushes[brushIndex];
                    BrushGeometry.Validate(brush);
                    ValidateSpatialBrush(entity, brush);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidDataException or NotSupportedException)
                {
                    throw new MapBuildLocationException(document,
                        new SelectionPath(entityIndex, Brush: brushIndex), exception);
                }
            }
            for (int terrainIndex = 0; terrainIndex < entity.Terrains.Count; terrainIndex++)
            {
                SelectionPath location = new(entityIndex, Terrain: terrainIndex);
                if (entity.ClassName != "worldspawn")
                    throw new MapBuildLocationException(document, location,
                        new NotSupportedException("Terrain must belong to worldspawn before compilation."));
                try
                {
                    ValidateSpatialTerrain(entity.Terrains[terrainIndex]);
                    MapSurfaceCompiler.ValidateTerrain(entity.Terrains[terrainIndex]);
                    _ = TerrainContents.ReadNonColliding(entity.Terrains[terrainIndex]);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidDataException or NotSupportedException)
                {
                    throw new MapBuildLocationException(document, location, exception);
                }
            }
            if (entityIndex == 0 || entity.ClassName is "func_group" or "misc_prefab") continue;
            SelectionPath entityLocation = new(entityIndex);
            if (entity.ClassName != "fx_origin" &&
                !GameplayEntityEditing.Types.Any(type => type.Name == entity.ClassName))
                throw new MapBuildLocationException(document, entityLocation,
                    new NotSupportedException($"Entity '{entity.ClassName}' is not supported by compilation."));
            if (!entity.TryGetOrigin(out _))
                throw new MapBuildLocationException(document, entityLocation,
                    new InvalidDataException($"Entity '{entity.ClassName}' needs a finite three-component origin."));
        }
    }

    internal static string GetGameModeSummary(MapDocument document)
    {
        bool freeForAll = document.Entities.Any(entity => entity.ClassName == "mp_dm_spawn");
        bool teamDeathmatch = TeamSpawns.All(name => document.Entities.Any(entity => entity.ClassName == name));
        return freeForAll && teamDeathmatch ? "Free-for-all and Team Deathmatch" :
            freeForAll ? "Free-for-all only. Add all three TDM spawn types to enable Team Deathmatch." :
            "Free-for-all spawns are required before building.";
    }

    internal static IEnumerable<MapEntity> BrushEntities(MapDocument document) =>
        document.Entities.Where(entity => entity != document.World && entity.Brushes.Count > 0);

    internal static bool IsLowerableInfoVolumeBrush(MapEntity entity, MapBrush brush) =>
        entity.ClassName == "info_volume" && brush.Faces.Count > 0 && !BrushGlass.IsGlass(brush) &&
        brush.Faces.All(face => face.Material == VolumeMaterial);

    internal static void ValidateVolumeMaterialUse(MapDocument document)
    {
        foreach (MapEntity entity in document.Entities)
        foreach (MapBrush brush in entity.Brushes)
            if (brush.Faces.Any(face => face.Material == VolumeMaterial) &&
                !IsLowerableInfoVolumeBrush(entity, brush))
                throw new NotSupportedException("The volume material requires every face of a non-glass info_volume brush.");
        if (document.Terrains.Any(terrain => terrain.Material == VolumeMaterial))
            throw new NotSupportedException("The volume material is supported only on info_volume brushes, not meshes.");
    }

    private static void ValidateSpatialTerrain(MapTerrain terrain)
    {
        if (SpatialBrushMaterial.IsSpatial(terrain.Material))
            throw new InvalidDataException($"'{terrain.Material}' needs a closed world brush. A mesh cannot define this volume.");
    }

    private static bool ValidateSpatialBrush(MapEntity entity, MapBrush brush)
    {
        if (!brush.Faces.Any(face => SpatialBrushMaterial.IsSpatial(face.Material))) return false;
        if (entity.ClassName is not ("worldspawn" or "func_group"))
            throw new InvalidDataException($"Portals and light-grid volumes must belong to the world or a static group. This brush belongs to '{entity.ClassName}'.");
        if (!brush.Faces.All(face => face.Material == SpatialBrushMaterial.LightGridVolume) &&
            !SpatialBrushMaterial.IsPortal(brush))
            throw new InvalidDataException("Use portal on the opening and portal_nodraw on its sides, or lightgrid_volume on every face of a light-grid brush.");
        if (BrushContents.ReadForCompilation(brush) is not (BrushKind.Structural or BrushKind.Detail) ||
            BrushGlass.Read(brush) is not null)
            throw new InvalidDataException("Remove collision or glass overrides from the portal or light-grid brush.");
        ValidateDirectives(brush.Directives, brushContents: true);
        return true;
    }

    internal static D3dbspFile CompileExpanded(MapDocument document, string assetName,
        IReadOnlyDictionary<string, MaterialSource> materials, IReadOnlyDictionary<string, XModelSource> models,
        MapBuildSettings settings, CancellationToken cancellationToken, IProgress<string>? progress)
    {
        ValidateVolumeMaterialUse(document);
        foreach (MapEntity entity in document.Entities.Where(entity => entity.ClassName == "info_volume"))
        foreach (MapBrush brush in entity.Brushes.Where(brush => IsLowerableInfoVolumeBrush(entity, brush)))
        foreach (MapFace face in brush.Faces)
            face.Material = CaulkMaterial.Name;
        if (!MapFogProperties.TryRead(document.World, out _, out string? fogError))
            throw new InvalidDataException(fogError);
        foreach (MapEntity group in document.Entities.Where(entity => entity.ClassName == "func_group").ToArray())
        {
            ValidateDirectives(group.Directives);
            if (group.PreservedPrimitives.Count != 0)
                throw new NotSupportedException("Editor groups containing preserved primitives cannot be compiled yet.");
            foreach (string key in group.Properties.Keys)
                if (key is not ("classname" or "targetname" or "origin" or "angles" or "angle"))
                    throw new NotSupportedException($"Editor group property '{key}' has no proven world-geometry compilation rule.");
            MapOrganization.Ungroup(document, group);
        }
        // This is an expanded build snapshot. The authored brushes stay in the .map,
        // while collision, surface lighting, spawn checks and the linker see only runtime geometry.
        var portalOpenings = new List<MapPolygon>();
        var lightGridVolumes = new List<MapBrush>();
        foreach (MapEntity entity in document.Entities)
        {
            foreach (MapTerrain terrain in entity.Terrains) ValidateSpatialTerrain(terrain);
            entity.Brushes.RemoveAll(brush =>
            {
                if (!ValidateSpatialBrush(entity, brush)) return false;
                BrushGeometry.Validate(brush);
                if (brush.Faces[0].Material == SpatialBrushMaterial.LightGridVolume)
                    lightGridVolumes.Add(brush);
                else
                    portalOpenings.AddRange(brush.GetPolygons().Where(p => p.Face.Material == SpatialBrushMaterial.Portal));
                return true;
            });
        }
        Vector3[] probeOrigins = Validate(document, assetName, materials);
        MapStageLighting stages = MapStageLighting.Read(document);
        materials = PrepareWaterMaterials(document, materials);
        materials = UseSourceMaterialNames(document, materials);
        var staticMaterialNames = document.Brushes.Where(brush => !BrushGlass.IsGlass(brush))
            .SelectMany(brush => brush.Faces).Select(face => face.Material)
            .Concat(document.Terrains.Select(terrain => terrain.Material)).ToHashSet(StringComparer.Ordinal);
        ClipMaterial[] baseMaterials = document.Brushes.SelectMany(brush => brush.Faces)
            .Select(face => face.Material).Concat(document.World.Terrains.Select(terrain => terrain.Material))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name =>
            {
                if (ClipBrushMaterial.IsMantle(name))
                    return new ClipMaterial
                    {
                        Name = name,
                        Contents = CollisionContents.Mantle,
                        SurfaceFlags = (name == ClipBrushMaterial.MantleOn
                            ? CollisionSurfaceFlags.MantleOn : CollisionSurfaceFlags.MantleOver) |
                            CollisionSurfaceFlags.NoImpact | CollisionSurfaceFlags.NoMarks |
                            CollisionSurfaceFlags.NoDraw | CollisionSurfaceFlags.NonSolid | CollisionSurfaceFlags.NoCastShadow
                    };
                if (ClipBrushMaterial.IsPlayerClip(name))
                    return new ClipMaterial { Name = name, Contents = (CollisionContents)ClipBrushMaterial.Contents,
                        SurfaceFlags = (CollisionSurfaceFlags)ClipBrushMaterial.SurfaceFlags };
                if (ClipBrushMaterial.IsWeaponClip(name))
                    return new ClipMaterial { Name = name, Contents = (CollisionContents)ClipBrushMaterial.WeaponBaseContents,
                        SurfaceFlags = (CollisionSurfaceFlags)ClipBrushMaterial.WeaponSurfaceFlags };
                if (ClipBrushMaterial.IsLadder(name))
                    return new ClipMaterial { Name = name, Contents = (CollisionContents)ClipBrushMaterial.Contents,
                        SurfaceFlags = (CollisionSurfaceFlags)ClipBrushMaterial.LadderSurfaceFlags };
                if (name == TriggerMaterial)
                    return new ClipMaterial { Name = name, Contents = CollisionContents.Solid,
                        SurfaceFlags = (CollisionSurfaceFlags)TriggerSurfaceFlags };
                if (CaulkMaterial.IsCaulk(name))
                    return new ClipMaterial { Name = name, Contents = (CollisionContents)CaulkMaterial.Contents,
                        SurfaceFlags = (CollisionSurfaceFlags)CaulkMaterial.SurfaceFlags };
                if (!materials.TryGetValue(name, out MaterialSource? material) ||
                    !material.IsWater && !File.Exists(material.ImagePath))
                    throw new InvalidDataException($"Material '{name}' is unavailable. Load its material and image in the asset browser before building.");
                if (GetWaterMaterialProfileIssue(material) is not null)
                    throw new NotSupportedException($"Water material '{name}' is outside the proven stock PS3 w_water/wc_water profile.");
                if (GetWorldMaterialProfileIssue(material, staticMaterialNames.Contains(name)) is not null)
                    throw new NotSupportedException($"Material '{name}' is outside the native lit world profile. Use an opaque, alpha-tested or standard alpha-blended world material.");
                // Native PS3 Rust and Highrise sky brushes use SKY|NOIMPACT|NOMARKS
                // and CONTENTS_SKY without CONTENTS_SOLID.
                return new ClipMaterial { Name = name, Contents = material.IsSky ? CollisionContents.Sky : (CollisionContents)material.GetCollisionContents(),
                    SurfaceFlags = material.IsSky ? CollisionSurfaceFlags.Sky | CollisionSurfaceFlags.NoImpact | CollisionSurfaceFlags.NoMarks : material.GetCollisionSurfaceFlags() };
            }).ToArray();
        var baseMaterialsByName = baseMaterials.ToDictionary(material =>
            material.Name ?? throw new InvalidDataException("A collision material has no name."), StringComparer.Ordinal);
        ClipMaterial[] clipMaterials = document.Brushes.SelectMany(brush =>
            {
                BrushKind kind = BrushContents.ReadForCompilation(brush);
                return brush.Faces.Select(face =>
                {
                    ClipMaterial material = baseMaterialsByName[face.Material];
                    return (face.Material, Contents: BrushContents.Compile(kind, (int)material.Contents));
                });
            })
            .Concat(document.World.Terrains.Select(terrain =>
                (terrain.Material, Contents: (int)baseMaterialsByName[terrain.Material].Contents)))
            .Distinct()
            .OrderBy(item => item.Material, StringComparer.Ordinal).ThenBy(item => item.Contents)
            .Select(item => new ClipMaterial
            {
                Name = item.Material,
                Contents = (CollisionContents)item.Contents,
                SurfaceFlags = baseMaterialsByName[item.Material].SurfaceFlags
            }).ToArray();
        progress?.Report("Compiling entities and brush collision…");
        MapEntsAsset entities = CompileEntities(document, assetName);
        ClipMapAsset collision = BrushCollisionCompiler.Compile(document, assetName, clipMaterials,
            baseMaterialsByName, entities);
        progress?.Report("Compiling terrain collision…");
        collision = TerrainCollisionCompiler.Append(collision,
            document.World.Terrains.Where(terrain => !TerrainContents.ReadNonColliding(terrain)).ToArray());
        var primaryLights = BrushRenderCompiler.CompilePrimaryLights(document, assetName, stages);
        var graphics = BrushRenderCompiler.Compile(document, assetName, collision, primaryLights, materials, models, probeOrigins, stages,
            portalOpenings, lightGridVolumes, settings, cancellationToken, progress);
        progress?.Report("Compiling breakable glass…");
        FxGlassSystem glass = BrushGlassCompiler.Compile(document, materials, graphics.DpvsPlanes.CellCount);
        progress?.Report("Assembling compiled map and model placements…");
        return stages.AppendStageMetadata(MapModelCompiler.Append(document, D3dbspUnlinker.Unlink([
            collision, primaryLights, graphics, entities,
            new GameWorldMpAsset
            {
                Name = assetName,
                GlassData = new GGlassData
                {
                    PieceCount = checked((int)glass.InitPieceCount),
                    GlassPieces = Enumerable.Range(0, checked((int)glass.InitPieceCount)).Select(_ => new GGlassPiece()).ToArray()
                }
            },
            new FxWorldAsset { Name = assetName, GlassSystem = glass }
        ], packWorldDrawsWithPaintMaterials: settings.PackWorldDraws ? settings.GroupPaintMaterials : null),
            models, primaryLights.PrimaryLights, stages));
    }

    internal static string? GetWaterMaterialProfileIssue(MaterialSource material)
    {
        if (!material.IsWater) return null;
        return (material.TechniqueSet is "w_water" or "wc_water") &&
            material.SurfaceTypeBits == MaterialSurfaceTypeBits.Water &&
            material.GameFlags == (MaterialGameFlags.NoMarks | MaterialGameFlags.HasReflection)
            ? null : "Water needs the stock PS3 w_water/wc_water technique, surface type and flags.";
    }

    internal static string? GetWorldMaterialProfileIssue(MaterialSource material, bool staticMaterial)
    {
        if (material.IsSky) return null;
        MaterialSurfaceState state = material.Surface;
        if (state.TechniqueType != MaterialTechniqueType.Lit) return "The material needs a Lit technique.";
        if (!material.TechniqueSetBasename.StartsWith("w_", StringComparison.Ordinal) && !material.UsesVertexColor &&
            (staticMaterial || !material.TechniqueSetBasename.StartsWith("m_", StringComparison.Ordinal)))
            return "Brushes and meshes need a world technique (w_) or vertex-color material.";
        if (state.IsBlended && !state.SupportsAlpha) return "The blended material needs supported alpha blending.";
        if (!state.IsBlended && !state.DepthWrite) return "The opaque material needs depth writing.";
        if (state.DepthTest is not (GfxDepthTest.Less or GfxDepthTest.LessThanOrEqual))
            return "The material needs a supported depth test.";
        if (state.SortKey is < 0 or >= 39) return "The material sort key is outside the native world range.";
        return null;
    }

    private static IReadOnlyDictionary<string, MaterialSource> PrepareWaterMaterials(MapDocument document,
        IReadOnlyDictionary<string, MaterialSource> materials)
    {
        // Give unedited stock water the same two-sided native surface path as
        // inspector-authored water, without modifying the user's source document.
        var prepared = new Dictionary<string, MaterialSource>(materials, StringComparer.Ordinal);
        var definitions = new Dictionary<string, WaterMaterialDefinition>(
            WaterMaterialAuthoring.ReadDefinitions(document.World.Properties), StringComparer.Ordinal);
        foreach (MapFace face in document.World.Brushes.SelectMany(brush => brush.Faces))
        {
            if (!prepared.TryGetValue(face.Material, out MaterialSource? source) || !source.IsWater ||
                WaterMaterialAuthoring.IsAuthoredMaterialName(face.Material)) continue;
            Vector4 color = source.WaterColor, reflection = source.EnvMapParms;
            WaterMaterialDefinition definition = WaterMaterialAuthoring.CreateDefinition(source.Name,
                color.X, color.Y, color.Z, 1, 1, reflection.X, reflection.Y, reflection.Z);
            definitions[definition.Name] = definition;
            prepared.TryAdd(definition.Name, source with { Name = definition.Name });
            face.Material = definition.Name;
        }
        WaterMaterialAuthoring.WriteDefinitions(document.World.Properties, definitions.Values);
        return prepared;
    }

    private static IReadOnlyDictionary<string, MaterialSource> UseSourceMaterialNames(MapDocument document,
        IReadOnlyDictionary<string, MaterialSource> materials)
    {
        // CompileExpanded owns a build snapshot. Resolve its references before collision,
        // render surfaces and lighting consume the same names, leaving the saved .map intact.
        var resolved = new Dictionary<string, MaterialSource>(materials, StringComparer.Ordinal);
        string SourceName(string name)
        {
            if (ClipBrushMaterial.IsCollisionOnly(name) || CaulkMaterial.IsCaulk(name) ||
                SpatialBrushMaterial.IsSpatial(name) || name is TriggerMaterial or VolumeMaterial)
                return name;
            if (!materials.TryGetValue(name, out MaterialSource? source)) return name;
            if (source.CatalogIssue is { } issue)
                throw new InvalidDataException($"Material '{name}' cannot compile. {issue}");
            resolved[source.Name] = source;
            return source.Name;
        }
        foreach (MapFace face in document.Brushes.SelectMany(brush => brush.Faces))
            face.Material = SourceName(face.Material);
        foreach (MapTerrain terrain in document.Terrains)
            terrain.Material = SourceName(terrain.Material);
        return resolved;
    }

    private static Vector3[] Validate(MapDocument document, string assetName, IReadOnlyDictionary<string, MaterialSource> materials)
    {
        var probeOrigins = new List<Vector3>();
        if (!assetName.StartsWith("maps/mp/mp_", StringComparison.Ordinal) ||
            !assetName.EndsWith(".d3dbsp", StringComparison.Ordinal) ||
            assetName[8..^7].Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_')))
            throw new ArgumentException("Use a map filename beginning with mp_ and containing only lowercase letters, numbers and underscores.");
        if (document.Entities.Count == 0 || document.Entities[0].ClassName != "worldspawn" ||
            document.Entities.Count(entity => entity.ClassName == "worldspawn") != 1)
            throw new InvalidDataException("The map must begin with exactly one worldspawn.");
        if (document.World.Brushes.Count == 0)
            throw new InvalidDataException("Create solid world brushes before building.");
        if (!document.Entities.Any(entity => entity.ClassName == "reflection_probe"))
            throw new InvalidDataException("Add a reflection_probe in Create → Gameplay entities → Lighting before building. It captures the map's reflections during compilation.");
        MapEntity world = document.World;
        var blockers = new List<(MapBrush Brush, bool CollisionOnly)>();
        var validatedProjections = new HashSet<(string Projection, Vector3 Normal)>();
        foreach (MapEntity owner in document.Entities)
        foreach (MapBrush brush in owner.Brushes)
        {
            BrushGeometry.Validate(brush);
            _ = BrushLighting.Read(brush);
            BrushKind kind = BrushContents.ReadForCompilation(brush);
            if (brush.Faces.Any(face => face.Material == TriggerMaterial) &&
                (!owner.ClassName.StartsWith("trigger_", StringComparison.Ordinal) || !brush.Faces.All(face => face.Material == TriggerMaterial) ||
                 kind is not (BrushKind.Structural or BrushKind.Detail)))
                throw new NotSupportedException("The trigger material requires every face of a trigger_* brush with no conflicting contents override.");
            var glassSettings = BrushGlass.Read(brush);
            if (kind == BrushKind.BreakableGlass)
            {
                if (owner != world)
                    throw new NotSupportedException("Breakable glass must belong to worldspawn before compilation.");
                if (glassSettings is null)
                    throw new InvalidDataException("Configure this pane with Brush type → Breakable glass before building.");
                _ = BrushGlass.ReadPane(brush);
            }
            else if (glassSettings is not null)
                throw new InvalidDataException("Glass settings require the Breakable glass brush type.");
            ValidateDirectives(brush.Directives, brushContents: true);
            if (brush.Faces.Any(face => ClipBrushMaterial.IsPlayerClip(face.Material)) &&
                !brush.Faces.All(face => ClipBrushMaterial.IsPlayerClip(face.Material)))
                throw new NotSupportedException("Apply clip_player to every face of a player clip brush. Mixed player clip and visible faces are not supported by compilation.");
            if (brush.Faces.Any(face => ClipBrushMaterial.IsWeaponClip(face.Material)) &&
                !brush.Faces.All(face => ClipBrushMaterial.IsWeaponClip(face.Material)))
                throw new NotSupportedException("Apply clip_weap to every face of a weapon clip brush. Mixed weapon clip and other faces are not supported by compilation.");
            if (brush.Faces.Any(face => ClipBrushMaterial.IsLadder(face.Material)) && kind != BrushKind.Ladder)
                throw new NotSupportedException("Apply ladder to every face of a ladder brush. Mixed ladder and other faces are not supported by compilation.");
            if (brush.Faces.Any(face => ClipBrushMaterial.IsMantle(face.Material)) &&
                (kind != BrushKind.Detail || owner != world || brush.Faces.Count != 6 ||
                 brush.Faces.Any(face => face.Material != brush.Faces[0].Material)))
                throw new InvalidDataException("Use either mantle_over or mantle_on on all six sides of a detail world brush.");
            if (kind == BrushKind.Ladder && owner != world)
                throw new NotSupportedException("Ladder collision must belong to worldspawn before compilation.");
            bool anySky = brush.Faces.Any(face => materials.TryGetValue(face.Material, out var material) && material.IsSky);
            bool sky = brush.Faces.All(face => materials.TryGetValue(face.Material, out var material) && material.IsSky);
            bool anyWater = brush.Faces.Any(face => materials.TryGetValue(face.Material, out var material) && material.IsWater);
            bool water = brush.Faces.All(face => materials.TryGetValue(face.Material, out var material) && material.IsWater);
            if (anySky && !sky)
                throw new NotSupportedException("Apply sky materials to every face of a sky brush. Mixed sky and solid faces are not supported by compilation yet.");
            if (anyWater && !water)
                throw new NotSupportedException("Apply native water materials to every face of a water brush. Mixed water and solid faces have no proven collision contents.");
            if (water && owner != world)
                throw new NotSupportedException("Native water is supported only on world brushes, not brush entities.");
            if (brush.Faces.Any(face => materials.TryGetValue(face.Material, out var material) && material.Ocean is not null) &&
                !brush.GetPolygons().Any(OceanSurfaceGeometry.IsTop))
                throw new NotSupportedException("Ocean waves require an upward horizontal water surface. Select a horizontal water top and apply ocean waves.");
            if (water && kind != BrushKind.Structural)
                throw new NotSupportedException("Native water already supplies its proven DETAIL|WATER contents. Remove the brush contents override.");
            if (sky && kind != BrushKind.Structural)
                throw new NotSupportedException("Brush contents directives require visible, non-sky world materials. Sky already defines its native contents.");
            if (owner == world && !sky && !water && BrushContents.BlocksPlayer(kind))
                blockers.Add((brush, brush.Faces.All(face => ClipBrushMaterial.IsCollisionOnly(face.Material))));
            foreach (MapFace face in brush.Faces)
            {
                Vector3 normal = face.Normal;
                if (!validatedProjections.Add((face.Projection, normal))) continue;
                var projection = SurfaceProjection.Parse(face.Projection);
                _ = projection.GetMapping(normal);
                var suffix = MapTokenizer.Tokenize(projection.Suffix);
                if (suffix.Count != 7 || suffix[0].Value != "lightmap_gray")
                    throw new NotSupportedException("Compilation requires the standard lightmap_gray face projection without extra face attributes.");
                _ = SurfaceProjection.Parse(string.Join(' ', suffix.Skip(1).Select(token => token.Value))).GetMapping(normal);
            }
        }
        foreach (MapEntity entity in document.Entities)
        {
            ValidateDirectives(entity.Directives);
            if (entity.PreservedPrimitives.Count != 0)
                throw new NotSupportedException("Compilation does not yet support preserved primitives.");
            if (entity == world)
            {
                foreach (MapTerrain terrain in entity.Terrains)
                {
                    MapSurfaceCompiler.ValidateTerrain(terrain);
                    _ = TerrainContents.ReadNonColliding(terrain);
                    if (materials.TryGetValue(terrain.Material, out var paintedMaterial) && !paintedMaterial.UsesVertexColor &&
                        terrain.Colors.Any(color => color != Vector4.One))
                        throw new NotSupportedException($"Material '{terrain.Material}' does not consume painted vertex color or alpha. Apply a wc_ world material before painting, or reset its vertex colors to white and alpha to 100%.");
                    if (terrain.Material == TriggerMaterial || ClipBrushMaterial.IsCollisionOnly(terrain.Material) ||
                        materials.TryGetValue(terrain.Material, out var material) && material.IsSky)
                        throw new NotSupportedException($"Material '{terrain.Material}' needs a brush volume and cannot be compiled on a mesh.");
                    if (materials.TryGetValue(terrain.Material, out var terrainMaterial) && terrainMaterial.IsWater)
                        throw new NotSupportedException("Native water requires a closed world-brush volume; water materials are not supported on terrain meshes.");
                }
                continue;
            }
            if (entity.Terrains.Count != 0)
                throw new NotSupportedException("Terrain must belong to worldspawn before compilation.");
            if (entity.ClassName == "fx_origin")
            {
                if (entity.Brushes.Count != 0 || entity.PreservedPrimitives.Count != 0)
                    throw new InvalidDataException("An FX or sound marker must be a point entity.");
                if (!entity.TryGetOrigin(out _))
                    throw new InvalidDataException("An FX or sound marker needs a finite three-component origin.");
                _ = EntityOrientation.Read(entity);
                continue;
            }
            DestructiblePresets.Validate(entity.Properties);
            GameplayEntityType? type = GameplayEntityEditing.Types.FirstOrDefault(type => type.Name == entity.ClassName);
            if (type is null)
                throw new NotSupportedException($"Entity '{entity.ClassName}' is not supported by compilation.");
            if (!entity.TryGetOrigin(out Vector3 origin))
                throw new InvalidDataException($"Entity '{entity.ClassName}' needs a finite three-component origin.");
            _ = EntityOrientation.Read(entity);
            if (type.UsesBrushes)
            {
                if (entity.Brushes.Count == 0) throw new InvalidDataException($"Entity '{entity.ClassName}' needs at least one convex brush.");
                if (entity.Properties.ContainsKey("model"))
                    throw new InvalidDataException($"Entity '{entity.ClassName}' has a manual model reference. Remove it; compilation assigns its brush model.");
                continue;
            }
            if (entity.Brushes.Count != 0)
                throw new InvalidDataException($"Point entity '{entity.ClassName}' cannot own brushes.");
            if (entity.ClassName == "misc_model") continue;
            if (entity.ClassName == RuntimePhysicsAuthoring.ClassName)
            {
                RuntimePhysicsAuthoring.Validate(entity.Properties);
                continue;
            }
            if (entity.ClassName is "script_model" or "misc_turret")
            {
                if (!XModelGeometry.IsModel(entity) || string.IsNullOrWhiteSpace(entity.Properties.GetValueOrDefault("model")))
                    throw new InvalidDataException($"A {entity.ClassName} requires a named XModel.");
                if (XModelGeometry.Scale(entity) != Vector3.One)
                    throw new NotSupportedException($"Runtime {entity.ClassName} scaling is not proven for this PS3 build. Set modelscale to 1 before compiling.");
                if (entity.ClassName == "misc_turret" && string.IsNullOrWhiteSpace(entity.Properties.GetValueOrDefault("weaponinfo")))
                    throw new InvalidDataException("A misc_turret requires a native weaponinfo asset name.");
                continue;
            }
            if (entity.ClassName == "trigger_radius" && !GameplayEntityEditing.TryRadiusDimensions(entity, out _, out _))
                throw new InvalidDataException("A trigger_radius requires positive finite radius and height.");
            if (entity.ClassName == "info_null")
            {
                ValidateLightTarget(document, entity);
                continue;
            }
            if (entity.ClassName == "light") ValidateLight(document, entity);
            if (entity.Properties.ContainsKey("model"))
                throw new NotSupportedException($"Entity '{entity.ClassName}' has a model reference; use misc_model for compiled static models.");
            bool probe = entity.ClassName == "reflection_probe";
            if (type.Category == "Spawns" || probe)
            {
                foreach (var (brush, collisionOnly) in blockers)
                {
                    if (probe && collisionOnly) continue;
                    if (ContainsPoint(brush, origin))
                        throw new InvalidDataException($"Entity '{entity.ClassName}' at {entity.Properties["origin"]} is inside a blocking brush. Move it into playable space.");
                }
            }
            if (probe)
            {
                foreach (string key in entity.Properties.Keys)
                    if (key is not ("classname" or "origin" or "angles" or "angle"))
                        throw new NotSupportedException($"Reflection probe property '{key}' is not supported by compilation.");
                probeOrigins.Add(origin);
            }
        }
        RequireEntity("mp_dm_spawn");
        RequireEntity("mp_global_intermission");
        if (document.Entities.Any(entity => TeamSpawns.Contains(entity.ClassName)))
            foreach (string name in TeamSpawns) RequireEntity(name);
        return probeOrigins.ToArray();

        static bool ContainsPoint(MapBrush brush, Vector3 point)
        {
            foreach (MapFace face in brush.Faces)
                if (BrushGeometry.Dot(face.Normal, point - face.A) > BrushGeometry.PlaneTolerance) return false;
            return true;
        }

        void RequireEntity(string name)
        {
            if (!document.Entities.Any(entity => entity.ClassName == name))
                throw new InvalidDataException($"Add a {name} entity in Create → Gameplay entities before building.");
        }
    }

    private static void ValidateLight(MapDocument document, MapEntity entity)
    {
        foreach (string key in entity.Properties.Keys)
            if (key is not ("classname" or "origin" or "angles" or "angle" or "targetname" or "target" or
                "def" or "radius" or "intensity" or "_color" or "fov_outer" or "fov_inner" or "exponent" or "spawnflags" or
                "dynamic_shadows" or "sweep_angle" or "sweep_time" or "sweep_plane"))
                throw new NotSupportedException($"Light property '{key}' is not supported by light compilation.");
        if (!MapLightProperties.TryRead(entity, out MapLightProperties properties, out string? error))
            throw new InvalidDataException(error);
        if (properties.SpawnFlags is not (0 or MapLightDefaults.PrimaryOmni or MapLightDefaults.PrimarySpot))
            throw new NotSupportedException("Only static lights, Primary omni and Primary spot lights are supported. Clear other light spawnflags before building.");
        if (!MapLight.TryCreate(entity, document.ResolveTargets(entity), out _, out error) && error is not null)
            throw new InvalidDataException(error);
    }

    private static void ValidateLightTarget(MapDocument document, MapEntity entity)
    {
        string? name = entity.Properties.GetValueOrDefault("targetname");
        if (string.IsNullOrWhiteSpace(name) || !document.Entities.Any(light => light.ClassName == "light" &&
            document.ResolveTargets(light).Contains(entity)))
            throw new NotSupportedException("An info_null must be a named light aim target before compilation. Use Create aim target in the Light inspector.");
        foreach (string key in entity.Properties.Keys)
            if (key is not ("classname" or "origin" or "angles" or "angle" or "targetname"))
                throw new NotSupportedException($"Light aim target property '{key}' is not supported by compilation.");
    }

    private static void ValidateDirectives(IEnumerable<string> directives, bool brushContents = false)
    {
        foreach (string directive in directives)
        {
            var tokens = MapTokenizer.Tokenize(directive);
            if (MapOrganization.IsLayerDirective(directive)) continue;
            if (brushContents && tokens.Count > 0 && !tokens[0].Quoted && tokens[0].Value is "contents" or "glass" or "lighting") continue;
            if (brushContents && MapToolFlags.ReadForCompilation(directive)) continue;
            throw new NotSupportedException($"Source directive '{directive}' is not supported by compilation.");
        }
    }

    private static MapEntsAsset CompileEntities(MapDocument document, string assetName)
    {
        var source = MapDocument.Create();
        source.Header.Clear();
        source.Entities.Clear();
        int brushModel = 0;
        foreach (MapEntity entity in document.Entities)
        {
            // Light authoring keys and aim markers stay out of MapEnts. Moving
            // primary lights receive native light controllers below.
            if (entity.ClassName is "light" or "info_null" or "fx_origin") continue;
            var point = new MapEntity();
            foreach (var property in entity.Properties)
            {
                if (entity == document.World && property.Key is
                    ("fog_color" or "fog_start" or "fog_half_distance" or "fog_max_opacity")) continue;
                point.Properties.Add(property.Key, property.Value);
            }
            if (entity.Brushes.Count > 0 && entity != document.World)
                point.Properties["model"] = $"*{++brushModel}";
            source.Entities.Add(point);
        }
        source.Entities.AddRange(MapMovingLightScripts.CreateRuntimeEntities(document));
        string text = MapWriter.Serialize(source);
        byte[] bytes = Encoding.GetEncoding(Encoding.Latin1.CodePage,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(text + '\0');
        return new MapEntsAsset
        {
            Name = assetName, EntityString = text, EntityStringBytes = bytes, NumEntityChars = bytes.Length,
            StageCount = 1,
            Stages = [new Stage { StageName = "stage 0", TriggerIndex = 1024, SunPrimaryLightIndex = 1 }]
        };
    }
}

internal sealed class MapBuildLocationException(MapDocument document, SelectionPath location, Exception cause)
    : Exception(cause.Message, cause)
{
    internal MapDocument Document { get; } = document;
    internal SelectionPath Location { get; } = location;
}
