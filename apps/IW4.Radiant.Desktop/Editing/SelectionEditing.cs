using System.Numerics;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Editing;

internal static class SelectionEditing
{
    internal static void Delete(EditorSession session)
    {
        object[] selected = WholeObjects(session);
        if (selected.Length == 0) return;
        session.Edit(() =>
        {
            foreach (object item in selected)
            {
                foreach (MapEntity entity in session.Document.Entities)
                {
                    if (item is MapBrush brush) entity.Brushes.Remove(brush);
                    if (item is MapTerrain terrain) entity.Terrains.Remove(terrain);
                }
                if (item is MapEntity selectedEntity) session.Document.Entities.Remove(selectedEntity);
            }
            session.Selection.Clear();
        });
    }

    internal static void Duplicate(EditorSession session)
    {
        object[] selected = WholeObjects(session);
        if (selected.Length == 0) return;
        session.Edit(() =>
        {
            var copies = new List<object>();
            foreach (object item in selected)
            {
                if (item is MapEntity selectedEntity)
                {
                    MapEntity copy = selectedEntity.Clone();
                    session.Document.Entities.Add(copy);
                    copies.Add(copy);
                    continue;
                }
                foreach (MapEntity entity in session.Document.Entities)
                {
                    if (item is MapBrush brush && entity.Brushes.Contains(brush))
                    {
                        MapBrush copy = brush.Clone(); entity.Brushes.Add(copy); copies.Add(copy); break;
                    }
                    if (item is MapTerrain terrain && entity.Terrains.Contains(terrain))
                    {
                        MapTerrain copy = terrain.Clone(); entity.Terrains.Add(copy); copies.Add(copy); break;
                    }
                }
            }
            session.Selection.SetRange(copies);
            SelectionTransforms.Translate(session, new Vector3(session.GridSize, session.GridSize, 0));
        });
    }

    internal static void ApplyMaterial(EditorSession session, string material)
    {
        BrushFaceSelection[] selectedFaces = session.Selection.Items.OfType<BrushFaceSelection>()
            .Where(face => face.Brush.Faces.Contains(face.Face) && session.Visibility.CanSelect(session.Document, face.Brush))
            .Distinct().ToArray();
        bool faceSelection = selectedFaces.Length > 0;
        BrushFaceSelection[] faces = faceSelection ? selectedFaces : SurfaceEditing.GetFaces(session).ToArray();
        MapTerrain[] terrains = faceSelection ? [] :
            session.Selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>()
                .Concat(session.Selection.Items.OfType<MapEntity>().SelectMany(entity => entity.Terrains))
                .Where(terrain => session.Visibility.CanSelect(session.Document, terrain)).Distinct().ToArray();
        ApplyMaterial(session, material, faces, terrains, faceSelection);
    }

    internal static void ApplyMaterial(EditorSession session, string material, BrushFaceSelection[] faces) =>
        ApplyMaterial(session, material, faces.Where(face => session.Visibility.CanSelect(session.Document, face.Brush))
            .Distinct().ToArray(), [], true);

    internal static void ApplyBrushToolMaterial(EditorSession session, string material, IReadOnlyList<MapBrush> brushes,
        BrushFaceSelection? portalFace = null)
    {
        var faces = brushes.SelectMany(brush => brush.Faces.Select(face => new BrushFaceSelection(brush, face))).ToArray();
        ApplyMaterial(session, material, faces, [], false, portalFace);
    }

    internal static void ValidateMaterial(string material)
    {
        if (string.IsNullOrWhiteSpace(material) || material.Any(char.IsWhiteSpace) || material.Any(char.IsControl) ||
            material.Contains("//", StringComparison.Ordinal) || material.Contains("/*", StringComparison.Ordinal) ||
            material.IndexOfAny(['"', '{', '}', '(', ')', ';']) >= 0)
            throw new ArgumentException("A material must be a single Radiant asset name.");
    }

    internal static int CountMaterialMatches(EditorSession session, string from, bool selectedOnly)
    {
        if (string.IsNullOrEmpty(from)) return 0;
        var (faces, terrains) = MaterialMatches(session, from, selectedOnly);
        return faces.Length + terrains.Length;
    }

    internal static int ReplaceMaterials(EditorSession session, string from, string to, bool selectedOnly)
    {
        if (string.IsNullOrEmpty(from)) throw new ArgumentException("Enter a material name to find.");
        ValidateMaterial(to);
        if (string.Equals(from, to, StringComparison.Ordinal)) return 0;
        var (faces, terrains) = MaterialMatches(session, from, selectedOnly);
        int count = faces.Length + terrains.Length;
        if (count == 0) return 0;
        session.Edit(() =>
        {
            foreach (MapFace face in faces) face.Material = to;
            foreach (MapTerrain terrain in terrains) terrain.Material = to;
        });
        return count;
    }

    private static (MapFace[] Faces, MapTerrain[] Terrains) MaterialMatches(EditorSession session, string from, bool selectedOnly)
    {
        IEnumerable<MapFace> faces;
        IEnumerable<MapTerrain> terrains;
        if (selectedOnly)
        {
            var brushes = session.Document.Brushes.ToHashSet(ReferenceEqualityComparer.Instance);
            var documentTerrains = session.Document.Terrains.ToHashSet(ReferenceEqualityComparer.Instance);
            faces = SurfaceEditing.GetFaces(session).Where(selection => brushes.Contains(selection.Brush))
                .Select(selection => selection.Face);
            terrains = session.Selection.Items.Select(EditorSelection.Owner).OfType<MapTerrain>()
                .Concat(session.Selection.Items.OfType<MapEntity>().SelectMany(entity => entity.Terrains))
                .Where(terrain => documentTerrains.Contains(terrain) &&
                    session.Visibility.CanSelect(session.Document, terrain)).Distinct();
        }
        else
        {
            faces = session.Document.Brushes.SelectMany(brush => brush.Faces);
            terrains = session.Document.Terrains;
        }
        return (faces.Where(face => string.Equals(face.Material, from, StringComparison.Ordinal)).ToArray(),
            terrains.Where(terrain => string.Equals(terrain.Material, from, StringComparison.Ordinal)).ToArray());
    }

    private static void ApplyMaterial(EditorSession session, string material, BrushFaceSelection[] faces,
        MapTerrain[] terrains, bool faceSelection, BrushFaceSelection? clickedFace = null)
    {
        ValidateMaterial(material);
        MaterialSource? source = session.Scene.ResolveMaterial?.Invoke(material);
        if (source?.IsWater == true)
        {
            if (terrains.Length > 0) throw new ArgumentException("Water needs a closed world brush.");
            if (faces.Length > 0)
            {
                WaterEditing.Apply(session, faces.Select(face => face.Brush).Distinct().ToArray(), source);
                return;
            }
        }
        bool tool = MaterialSource.IsEditorOnlyMaterial(material, source);
        bool volume = tool && BrushToolEditing.RequiresBrush(material);
        if (volume && terrains.Length > 0)
            throw new ArgumentException($"Choose a brush for {material}. A patch cannot enclose a volume.");

        var assignments = new List<(MapBrush Brush, IReadOnlyCollection<MapFace>? Openings)>();
        var painted = new List<MapFace>();
        foreach (var group in faces.GroupBy(selection => selection.Brush))
        {
            MapBrush brush = group.Key;
            if (material == ClipBrushMaterial.Ladder &&
                session.Visibility.BrushOwner(session.Document, brush)?.ClassName is not ("worldspawn" or "func_group"))
                throw new ArgumentException("Ladders require static world or group brushes.");
            if (tool && (volume || group.Count() == brush.Faces.Count))
            {
                IReadOnlyCollection<MapFace>? openings = null;
                if (material == SpatialBrushMaterial.Portal)
                {
                    if (clickedFace?.Brush == brush) openings = [clickedFace.Face];
                    else if (faceSelection && group.Count() < brush.Faces.Count)
                        openings = group.Select(selection => selection.Face).ToArray();
                }
                if (!BrushToolEditing.Matches(brush, material, openings)) assignments.Add((brush, openings));
            }
            else painted.AddRange(group.Select(selection => selection.Face).Where(face => face.Material != material));
        }

        session.Material = material;
        if (assignments.Count == 0 && painted.Count == 0 && terrains.All(terrain => terrain.Material == material))
        {
            session.Refresh();
            return;
        }
        session.Edit(() =>
        {
            foreach (var (brush, openings) in assignments) BrushToolEditing.SetMaterial(brush, material, openings);
            foreach (MapFace face in painted) face.Material = material;
            foreach (MapTerrain terrain in terrains) terrain.Material = material;
        });
    }

    private static object[] WholeObjects(EditorSession session)
    {
        if (session.Selection.Items.Any(item => item is BrushFaceSelection or BrushVertexSelection or TerrainVertexSelection))
            throw new ArgumentException("Select whole objects to duplicate or delete. Use the clipper to remove part of a brush.");
        return session.Selection.Items.Where(item => SelectionGeometry.CanTransform(item) &&
            session.Visibility.CanSelect(session.Document, item)).ToArray();
    }
}
