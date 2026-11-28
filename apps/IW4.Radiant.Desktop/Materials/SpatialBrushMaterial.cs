using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Materials;

internal static class SpatialBrushMaterial
{
    internal const string Portal = "portal";
    internal const string PortalNoDraw = "portal_nodraw";
    internal const string LightGridVolume = "lightgrid_volume";

    internal static bool IsSpatial(string name) => name is Portal or PortalNoDraw or LightGridVolume;

    internal static bool IsPortal(MapBrush brush) =>
        brush.Faces.Any(face => face.Material == Portal) &&
        brush.Faces.Any(face => face.Material == PortalNoDraw) &&
        brush.Faces.All(face => face.Material is Portal or PortalNoDraw);

    internal static bool IsToolBrush(MapBrush brush) => brush.Faces.Count > 0 &&
        brush.Faces.All(face => IsSpatial(face.Material));
}
