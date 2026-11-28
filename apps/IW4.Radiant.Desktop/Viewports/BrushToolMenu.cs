using Avalonia.Controls;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Viewports;

internal static class BrushToolMenu
{
    internal static MenuItem Create(EditorSession session, MapDocument document, object? hit,
        MapBrush? clickedBrush, BrushFaceSelection? portalFace, IEnumerable<string> availableTools,
        Action<string, IReadOnlyList<MapBrush>, BrushFaceSelection?> applyTool,
        Action<BrushKind> classify, Action water, Action<MapEntity> inspectEntity,
        Action<string> status, Func<bool> isCurrent)
    {
        var menu = new MenuItem { Header = "Brush type" };
        var tool = new MenuItem { Header = "Tool material" };
        string[] common = [ClipBrushMaterial.PlayerClip, ClipBrushMaterial.WeaponClip,
            ClipBrushMaterial.Ladder, "portal", "lightgrid_volume", CaulkMaterial.Name,
            "trigger", "hint", "nodraw", "mantle_on"];

        bool Live(MapBrush brush) =>
            (document.World.Brushes.Contains(brush) || document.Entities.Any(entity => entity.Brushes.Contains(brush))) &&
            session.Visibility.CanSelect(document, brush);

        MapBrush[] Targets()
        {
            if (!isCurrent() || clickedBrush is not null && !Live(clickedBrush)) return [];
            // A click inside a selected brush uses the selected brushes. A click on an
            // unselected brush targets that brush without selecting its whole entity.
            MapBrush[] selected = session.Selection.Items.Select(EditorSelection.Owner).OfType<MapBrush>()
                .Distinct().Where(Live).ToArray();
            if (clickedBrush is not null)
                return selected.Contains(clickedBrush) ? selected : [clickedBrush];
            return hit is null ? selected : [];
        }

        MapBrush[] initial = Targets();
        if (initial.Length == 0)
        {
            menu.IsEnabled = false;
            return menu;
        }

        void AddTool(MenuItem parent, string name)
        {
            var item = new MenuItem { Header = MaterialSource.ToolLabel(name) };
            ToolTip.SetTip(item, name);
            item.Click += (_, _) =>
            {
                MapBrush[] brushes = Targets();
                if (brushes.Length == 0) return;
                BrushFaceSelection? face = portalFace is { } candidate && brushes.Contains(candidate.Brush) &&
                    candidate.Brush.Faces.Contains(candidate.Face) ? candidate : null;
                applyTool(name, brushes, face);
            };
            parent.Items.Add(item);
        }

        HashSet<string> available = availableTools.ToHashSet(StringComparer.Ordinal);
        foreach (string name in common)
            if (available.Contains(name)) AddTool(tool, name);
        string[] remaining = available.Except(common, StringComparer.Ordinal)
            .OrderBy(MaterialSource.ToolLabel, StringComparer.OrdinalIgnoreCase).ToArray();
        if (remaining.Length > 0)
        {
            var more = new MenuItem { Header = "More tool materials" };
            foreach (var category in remaining.GroupBy(name => name.Split('_')[0])
                         .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                var group = new MenuItem { Header = char.ToUpperInvariant(category.Key[0]) + category.Key[1..] };
                foreach (string name in category) AddTool(group, name);
                more.Items.Add(group);
            }
            tool.Items.Add(new Separator());
            tool.Items.Add(more);
        }
        menu.Items.Add(tool);
        menu.Items.Add(new Separator());
        foreach (var (label, kind) in new[]
                 {
                     ("Structural", BrushKind.Structural), ("Detail", BrushKind.Detail),
                     ("Non Collide", BrushKind.NonColliding), ("Breakable glass", BrushKind.BreakableGlass)
                 })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                MapBrush[] brushes = Targets();
                if (brushes.Length == 0) return;
                session.SelectRange(brushes);
                classify(kind);
            };
            menu.Items.Add(item);
        }
        var waterItem = new MenuItem { Header = "Water" };
        ToolTip.SetTip(waterItem, "Apply water to selected brushes or the brush under the pointer.");
        waterItem.Click += (_, _) =>
        {
            MapBrush[] brushes = Targets();
            if (brushes.Length == 0) return;
            session.SelectRange(brushes);
            water();
        };
        menu.Items.Add(waterItem);

        var triggers = new MenuItem { Header = "Create trigger entity" };
        var volumes = new MenuItem { Header = "Create volume entity" };
        foreach (GameplayEntityType type in GameplayEntityEditing.Types.Where(type =>
                     type.Creation == GameplayEntityCreation.Brush &&
                     (type.Name.StartsWith("trigger_", StringComparison.Ordinal) || type.Name is "stage" or "info_volume")))
        {
            var item = new MenuItem { Header = type.Name };
            ToolTip.SetTip(item, type.Description);
            item.Click += (_, _) =>
            {
                MapBrush[] brushes = Targets();
                if (brushes.Length == 0 || brushes.Any(brush => !document.World.Brushes.Contains(brush))) return;
                try
                {
                    session.SelectRange(brushes);
                    MapEntity entity = GameplayEntityEditing.CreateBrushEntity(session, type.Name);
                    inspectEntity(entity);
                    status($"Created {type.Name}.");
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException)
                { status(exception.Message); }
            };
            (type.Name.StartsWith("trigger_", StringComparison.Ordinal) ? triggers : volumes).Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(triggers);
        menu.Items.Add(volumes);

        tool.IsEnabled = available.Count > 0;
        bool allWorld = initial.All(brush => document.World.Brushes.Contains(brush));
        waterItem.IsEnabled = triggers.IsEnabled = volumes.IsEnabled = allWorld;
        return menu;
    }
}
