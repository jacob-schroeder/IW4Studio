using System.Numerics;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Rendering;

namespace IW4.Radiant.Desktop.Editing;

internal static class SurfaceRaycast
{
    internal static bool RayBounds(Vector3 origin, Vector3 direction, (Vector3 Min, Vector3 Max) bounds)
    {
        // Leave roundoff around world-space bounds to the exact triangle predicate.
        double enter = 0, exit = double.PositiveInfinity;
        return Axis(origin.X, direction.X, bounds.Min.X, bounds.Max.X, ref enter, ref exit) &&
            Axis(origin.Y, direction.Y, bounds.Min.Y, bounds.Max.Y, ref enter, ref exit) &&
            Axis(origin.Z, direction.Z, bounds.Min.Z, bounds.Max.Z, ref enter, ref exit);

        static bool Axis(float origin, float direction, float minimum, float maximum,
            ref double enter, ref double exit)
        {
            const double roundoff = 8.0 / 8388608.0;
            if (!float.IsFinite(origin) || !float.IsFinite(direction) ||
                !float.IsFinite(minimum) || !float.IsFinite(maximum)) return true;
            double padding = (Math.Abs((double)origin) +
                Math.Max(Math.Abs((double)minimum), Math.Abs((double)maximum))) * roundoff;
            double min = minimum - padding, max = maximum + padding;
            if (direction == 0) return origin >= min && origin <= max;
            double first = (min - origin) / direction, second = (max - origin) / direction;
            enter = Math.Max(enter, Math.BitDecrement(Math.Min(first, second)));
            exit = Math.Min(exit, Math.BitIncrement(Math.Max(first, second)));
            return enter <= exit;
        }
    }

    internal static bool RayTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c,
        out float distance)
    {
        distance = 0;
        // Thin terrain and model triangles need double intermediates for the
        // hit predicate, even though callers store the final distance as float.
        double e1x = (double)b.X - a.X, e1y = (double)b.Y - a.Y, e1z = (double)b.Z - a.Z;
        double e2x = (double)c.X - a.X, e2y = (double)c.Y - a.Y, e2z = (double)c.Z - a.Z;
        double px = direction.Y * e2z - direction.Z * e2y;
        double py = direction.Z * e2x - direction.X * e2z;
        double pz = direction.X * e2y - direction.Y * e2x;
        double determinant = e1x * px + e1y * py + e1z * pz;
        if (Math.Abs(determinant) < 0.000001) return false;
        double tx = (double)origin.X - a.X, ty = (double)origin.Y - a.Y, tz = (double)origin.Z - a.Z;
        double u = (tx * px + ty * py + tz * pz) / determinant;
        if (u < 0 || u > 1) return false;
        double qx = ty * e1z - tz * e1y, qy = tz * e1x - tx * e1z, qz = tx * e1y - ty * e1x;
        double v = (direction.X * qx + direction.Y * qy + direction.Z * qz) / determinant;
        if (v < 0 || u + v > 1) return false;
        distance = (float)((e2x * qx + e2y * qy + e2z * qz) / determinant);
        if (!float.IsFinite(distance) || distance < 0) return false;
        return true;
    }

    internal static bool TryHit(MapDocument document, Vector3 origin, Vector3 direction,
        Func<string, XModelSource?> resolveModel, Func<string, MaterialSource?>? resolveMaterial,
        IReadOnlySet<MapEntity>? excluded, out Vector3 point, out Vector3 normal,
        Func<string, bool>? visibleMaterial = null)
        => TryHit(document, origin, direction, resolveModel, resolveMaterial, excluded, includeModels: true,
            out point, out normal, visibleMaterial);

    internal static bool TryHitSurfaces(MapDocument document, Vector3 origin, Vector3 direction,
        Func<string, MaterialSource?>? resolveMaterial, out Vector3 point, out Vector3 normal,
        Func<string, bool>? visibleMaterial = null)
        => TryHit(document, origin, direction, _ => null, resolveMaterial, null, includeModels: false,
            out point, out normal, visibleMaterial);

    private static bool TryHit(MapDocument document, Vector3 origin, Vector3 direction,
        Func<string, XModelSource?> resolveModel, Func<string, MaterialSource?>? resolveMaterial,
        IReadOnlySet<MapEntity>? excluded, bool includeModels, out Vector3 point, out Vector3 normal,
        Func<string, bool>? visibleMaterial)
    {
        float closest = float.PositiveInfinity;
        Vector3 hitNormal = Vector3.Zero;
        foreach (var entity in document.Entities)
        {
            if (excluded?.Contains(entity) == true) continue;
            if (!GameplayEntityEditing.IsBrushVolume(entity))
            {
                foreach (var brush in entity.Brushes)
                {
                    if (!RayBounds(origin, direction, brush.GetBounds())) continue;
                    foreach (var polygon in brush.GetPolygons())
                        for (int index = 1; index < polygon.Vertices.Length - 1; index++)
                            Consider(polygon.Vertices[0], polygon.Vertices[index], polygon.Vertices[index + 1], polygon.Face.Material);
                }
            }
            foreach (var terrain in entity.Terrains)
            {
                if (terrain.IsCurve && !RayBounds(origin, direction, terrain.GetPickingBounds())) continue;
                var surface = terrain.GetPickingSurface();
                if (surface.Vertices.Length == 0 || !RayBounds(origin, direction, surface.GetBounds())) continue;
                foreach (var (a, b, c) in surface.GetTriangles())
                    Consider(surface.Vertices[a], surface.Vertices[b], surface.Vertices[c], terrain.Material);
            }
            if (includeModels && XModelGeometry.IsModel(entity) && resolveModel(entity.Properties["model"]) is { } model)
            {
                if (model.Document.Vertices.Count != 0 &&
                    !RayBounds(origin, direction, XModelGeometry.EnclosingBounds(entity, model))) continue;
                foreach (var triangle in XModelGeometry.GetTriangles(entity, model))
                    Consider(triangle.A.Position, triangle.B.Position, triangle.C.Position, triangle.Material);
            }
        }
        normal = hitNormal;
        point = float.IsFinite(closest) ? origin + direction * closest : Vector3.Zero;
        return float.IsFinite(closest);

        void Consider(Vector3 a, Vector3 b, Vector3 c, string material)
        {
            if (!RayTriangle(origin, direction, a, b, c, out float distance) || distance >= closest) return;
            if (ClipBrushMaterial.IsCollisionOnly(material) ||
                visibleMaterial is not null && !visibleMaterial(material)) return;
            if (resolveMaterial?.Invoke(material) is { IsSky: true }) return;
            Vector3 triangleNormal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            if (Vector3.Dot(triangleNormal, direction) > 0) triangleNormal = -triangleNormal;
            closest = distance;
            hitNormal = triangleNormal;
        }
    }
}
