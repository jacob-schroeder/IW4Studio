using System.Numerics;
using static IW4.Radiant.Desktop.Materials.SpatialBrushMaterial;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;

namespace IW4.Radiant.Desktop.Editing;

internal static class BrushToolEditing
{
    internal static bool RequiresBrush(string material) => ClipBrushMaterial.IsCollisionOnly(material) ||
        material is Portal or LightGridVolume or "trigger" or "volume";

    internal static void SetMaterial(MapBrush brush, string name, IReadOnlyCollection<MapFace>? portalFaces = null)
    {
        BrushKind kind = name switch
        {
            ClipBrushMaterial.PlayerClip => BrushKind.PlayerClip,
            ClipBrushMaterial.WeaponClip => BrushKind.WeaponClip,
            ClipBrushMaterial.Ladder => BrushKind.Ladder,
            _ => BrushKind.Structural
        };
        if (kind != BrushKind.Structural)
        {
            BrushContents.Set(brush, kind);
            return;
        }
        if (brush.Directives.Count > 0)
            BrushContents.Set(brush, BrushContents.Read(brush) == BrushKind.Detail ? BrushKind.Detail : BrushKind.Structural);
        if (name == Portal)
        {
            if (portalFaces is null)
            {
                // Retain the opening of an existing portal, including multi-face portals.
                if (IsPortal(brush)) return;
                var largest = brush.GetPolygons().Where(p => p.Vertices.Length >= 3).MaxBy(Area);
                if (largest is null) throw new ArgumentException("Choose a brush with a polygon for the portal opening.");
                portalFaces = [largest.Face];
            }
            foreach (MapFace face in brush.Faces)
                face.Material = portalFaces.Contains(face) ? Portal : PortalNoDraw;
            return;
        }
        foreach (MapFace face in brush.Faces) face.Material = name;
    }

    internal static bool Matches(MapBrush brush, string material, IReadOnlyCollection<MapFace>? openings)
    {
        if (ClipBrushMaterial.IsCollisionOnly(material))
            return brush.Directives.Count == 0 && brush.Faces.All(face => face.Material == material);
        if (BrushContents.Read(brush) is not (BrushKind.Structural or BrushKind.Detail)) return false;
        if (material != Portal) return brush.Faces.All(face => face.Material == material);
        return openings is null ? IsPortal(brush) :
            brush.Faces.All(face => face.Material == (openings.Contains(face) ? Portal : PortalNoDraw));
    }

    private static float Area(MapPolygon polygon)
    {
        Vector3 sum = default;
        Vector3[] vertices = polygon.Vertices;
        for (int i = 2; i < vertices.Length; i++)
            sum += Vector3.Cross(vertices[i - 1] - vertices[0], vertices[i] - vertices[0]);
        return sum.LengthSquared();
    }
}
