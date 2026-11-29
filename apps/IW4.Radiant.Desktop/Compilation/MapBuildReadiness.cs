using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Compilation;

internal enum MapBuildIssueKind
{
    WorldBrush, Entity, Sunlight, Material
}

internal sealed record MapBuildIssue(MapBuildIssueKind Kind, string Message, string Action,
    SelectionPath? Location = null, string? EntityClass = null);

internal sealed class MapBuildReadinessException(IReadOnlyList<MapBuildIssue> issues)
    : IOException(string.Join(Environment.NewLine, issues.Select(issue => issue.Message)))
{
    internal IReadOnlyList<MapBuildIssue> Issues { get; } = issues;
}

internal static class MapBuildReadiness
{
    internal static void RequireReady(MapDocument source, MapDocument expanded,
        IReadOnlyDictionary<string, MaterialSource> materials)
    {
        MapBuildIssue[] issues = FindIssues(source, expanded, materials);
        if (issues.Length != 0) throw new MapBuildReadinessException(issues);
    }

    private static MapBuildIssue[] FindIssues(MapDocument source, MapDocument expanded,
        IReadOnlyDictionary<string, MaterialSource> materials)
    {
        // The caller supplies the exact strict prefab-expanded snapshot used by compilation.
        var issues = new List<MapBuildIssue>();
        if (!expanded.Entities.Where(entity => entity.ClassName is "worldspawn" or "func_group")
                .SelectMany(entity => entity.Brushes).Any(brush => brush.Faces.All(face => !SpatialBrushMaterial.IsSpatial(face.Material))))
            issues.Add(new(MapBuildIssueKind.WorldBrush, "Draw a solid world brush to give the map geometry.", "Draw brush"));

        var classes = expanded.Entities.Select(entity => entity.ClassName).ToHashSet(StringComparer.Ordinal);
        void RequireEntity(string name, string message, string action)
        {
            if (!classes.Contains(name)) issues.Add(new(MapBuildIssueKind.Entity, message, action, EntityClass: name));
        }
        RequireEntity("reflection_probe", "Add a reflection_probe to capture reflections.", "Place probe");
        RequireEntity("mp_dm_spawn", "Add an mp_dm_spawn for free-for-all play.", "Place spawn");
        RequireEntity("mp_global_intermission", "Add an mp_global_intermission camera.", "Place intermission");
        if (MapCompiler.TeamSpawns.Any(classes.Contains))
            foreach (string name in MapCompiler.TeamSpawns)
                RequireEntity(name, $"Add a {name} to complete Team Deathmatch spawns.", "Place spawn");
        if (!MapSunProperties.TryRead(expanded.World, out MapSunProperties? sunlight, out string? error) || sunlight is null)
            issues.Add(new(MapBuildIssueKind.Sunlight,
                error ?? "Author worldspawn sunlight before building.", "Open Environment"));

        var staticNames = expanded.Brushes.Where(brush => !BrushGlass.IsGlass(brush))
            .SelectMany(brush => brush.Faces).Select(face => face.Material)
            .Concat(expanded.Terrains.Select(terrain => terrain.Material))
            .ToHashSet(StringComparer.Ordinal);
        var used = expanded.Brushes.SelectMany(brush => brush.Faces).Select(face => face.Material)
            .Concat(expanded.Entities.Where(entity => entity.ClassName is "worldspawn" or "func_group")
                .SelectMany(entity => entity.Terrains).Select(terrain => terrain.Material))
            .Where(name => !ClipBrushMaterial.IsCollisionOnly(name) && !CaulkMaterial.IsCaulk(name) &&
                !SpatialBrushMaterial.IsSpatial(name) && name != MapCompiler.TriggerMaterial &&
                name != MapCompiler.VolumeMaterial)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Dictionary<string, SelectionPath>? locations = null;
        foreach (string name in used)
        {
            string? materialError = materials.TryGetValue(name, out MaterialSource? material)
                ? material.CatalogIssue : null;
            materialError ??= material is null ||
                !material.IsWater && !File.Exists(material.ImagePath)
                ? "Load the material and its image in the Materials browser."
                : MapCompiler.GetWaterMaterialProfileIssue(material) ??
                  MapCompiler.GetWorldMaterialProfileIssue(material, staticNames.Contains(name));
            if (materialError is null) continue;
            locations ??= IndexSourceMaterials(source);
            SelectionPath? location = locations.TryGetValue(name, out var path) ? path : null;
            issues.Add(new(MapBuildIssueKind.Material,
                $"Material '{name}' cannot compile on this map. {materialError}",
                location is null ? "Open materials" : "Show in map", location));
        }
        return issues.ToArray();
    }

    private static Dictionary<string, SelectionPath> IndexSourceMaterials(MapDocument source)
    {
        var locations = new Dictionary<string, SelectionPath>(StringComparer.Ordinal);
        for (int entityIndex = 0; entityIndex < source.Entities.Count; entityIndex++)
        {
            MapEntity entity = source.Entities[entityIndex];
            for (int brushIndex = 0; brushIndex < entity.Brushes.Count; brushIndex++)
                foreach (MapFace face in entity.Brushes[brushIndex].Faces)
                    locations.TryAdd(face.Material, new SelectionPath(entityIndex, Brush: brushIndex));
            for (int terrainIndex = 0; terrainIndex < entity.Terrains.Count; terrainIndex++)
                locations.TryAdd(entity.Terrains[terrainIndex].Material, new SelectionPath(entityIndex, Terrain: terrainIndex));
        }
        return locations;
    }
}
