using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// Compiled maps retain entity ownership and material roles, but no editor
// layers. Organize in place so entity order, brush models and targets survive.
internal static class RecoveredMapLayers
{
    private const string CaulkBrushes = "World/Caulk brushes";

    internal static string CreateTerrainLayer(MapDocument document, int slot)
    {
        const string group = "Layered surfaces";
        if (slot == 0) MapOrganization.DeclareLayer(document, group);
        string name = slot == 0 ? $"{group}/Base" : $"{group}/Overlay {slot}";
        MapOrganization.DeclareLayer(document, name);
        return name;
    }

    internal static void Assign(MapDocument document, IReadOnlySet<string> sky, int missionStart)
    {
        var world = document.World;
        var layers = new HashSet<string>(MapOrganization.Layers(document), StringComparer.Ordinal);
        for (int index = 0; index < document.Entities.Count; index++)
        {
            var entity = document.Entities[index];
            string? layer = entity == world ? null : EntityLayer(entity);
            if (index >= missionStart)
                layer = entity.ClassName == "fx_origin" ? "Spec Ops/Effects" :
                    entity.Brushes.Count > 0 ? "Spec Ops/Triggers" : "Spec Ops/Entities";
            if (layer is not null) Place(entity, layer);
            foreach (var brush in entity.Brushes)
                Place(brush, layer ?? BrushLayer(brush, sky));
            foreach (var terrain in entity.Terrains)
            {
                // Terrain stacks and unmatched ClipMap shells already have layers.
                if (MapOrganization.Layer(terrain) != MapOrganization.GlobalLayer) continue;
                Place(terrain, layer ?? TerrainLayer(terrain, sky));
            }
        }

        void Place(object item, string layer)
        {
            if (layers.Add(layer))
            {
                int separator = layer.IndexOf('/');
                if (separator >= 0 && layers.Add(layer[..separator]))
                    MapOrganization.DeclareLayer(document, layer[..separator]);
                MapOrganization.DeclareLayer(document, layer, hidden: layer == CaulkBrushes);
            }
            MapOrganization.Assign(item, layer);
        }
    }

    private static string BrushLayer(MapBrush brush, IReadOnlySet<string> sky)
    {
        // The visible skin may be a separate mesh. Keep the complete collision
        // solid editable without covering it or intercepting selection.
        if (brush.Faces.All(face => CaulkMaterial.IsCaulk(face.Material))) return CaulkBrushes;
        if (brush.Faces.Any(face => sky.Contains(face.Material))) return "World/Sky";
        if (brush.Faces.All(face => MaterialSource.IsEditorOnlyMaterial(face.Material, null)))
            return "World/Tool brushes";
        return BrushContents.Read(brush) switch
        {
            BrushKind.NonColliding => "World/Non-colliding brushes",
            BrushKind.Detail => "World/Detail brushes",
            _ => "World/Structural brushes"
        };
    }

    private static string TerrainLayer(MapTerrain terrain, IReadOnlySet<string> sky)
    {
        if (sky.Contains(terrain.Material)) return "World/Sky";
        if (terrain.Material.StartsWith('*')) return "World/Layered surfaces";
        return TerrainContents.ReadNonColliding(terrain) ? "World/Non-colliding patches" : "World/Solid patches";
    }

    private static string EntityLayer(MapEntity entity) => entity.ClassName switch
    {
        "misc_model" => "Static models",
        "reflection_probe" => "Lighting/Reflection probes",
        "stage" => "Lighting/Stages",
        "light" or "info_null" => "Lighting/Lights and targets",
        "fx_origin" => entity.Properties.ContainsKey("is_sound") ? "Audio" : "Effects",
        _ => "Gameplay/" + (GameplayEntityEditing.Types.FirstOrDefault(type => type.Name == entity.ClassName)?.Category ?? "Other")
    };
}
