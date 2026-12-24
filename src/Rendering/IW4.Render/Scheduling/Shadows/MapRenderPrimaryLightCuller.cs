using System.Numerics;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;

namespace IW4.Render.Scheduling.Shadows;

// TU1.14 0x3674E0 and 0x368C60 use the same light-local hulls, with
// different support distances for the view sphere and linked entity boxes.
internal static class MapRenderPrimaryLightCuller
{
    internal static bool IntersectsViewSphere(
        ComPrimaryLight light, GfxLightRegion region, Vector3 viewOrigin, float radius)
    {
        Vector3 delta = viewOrigin - Origin(light);
        float reach = radius + light.Radius;
        if (delta.LengthSquared() >= reach * reach)
            return false;

        // 0x25CAB0. The stored direction points back toward the light.
        if (light.Type == GfxLightType.Spot && light.CosHalfFovExpanded >= 0f)
        {
            Vector3 direction = Direction(light);
            float axial = Vector3.Dot(delta, direction);
            if (axial >= radius)
                return false;

            float cosine = light.CosHalfFovExpanded;
            float boundary = axial * MathF.Sqrt(1f - cosine * cosine) - radius;
            if (boundary * boundary <= (delta - axial * direction).LengthSquared() * cosine * cosine)
                return false;
        }

        return IntersectsRegion(region, delta, Vector3.Zero, radius);
    }

    internal static bool IntersectsBounds(
        ComPrimaryLight light, GfxLightRegion region, Vector3 center, Vector3 halfSize,
        out float distanceSquared)
    {
        Vector3 delta = center - Origin(light);
        distanceSquared = delta.LengthSquared();
        Vector3 separation = Vector3.Max(Vector3.Abs(delta) - halfSize, Vector3.Zero);
        if (separation.LengthSquared() > light.Radius * light.Radius)
            return false;

        if (light.Type == GfxLightType.Spot && light.CosHalfFovExpanded >= 0f &&
            OutsideCone(delta, halfSize, Direction(light), light.CosHalfFovExpanded))
            return false;

        return IntersectsRegion(region, delta, halfSize, 0f);
    }

    private static Vector3 Origin(ComPrimaryLight light) =>
        new(light.Origin.X, light.Origin.Y, light.Origin.Z);

    private static Vector3 Direction(ComPrimaryLight light) =>
        new(light.Dir.X, light.Dir.Y, light.Dir.Z);

    // 0x25CB58 first tests the apex plane, then the cone tangent nearest the box.
    private static bool OutsideCone(Vector3 delta, Vector3 halfSize, Vector3 direction, float cosine)
    {
        float axial = Vector3.Dot(delta, direction);
        if (axial >= Vector3.Dot(halfSize, Vector3.Abs(direction)))
            return true;

        Vector3 lateral = delta - axial * direction;
        float lateralSquared = lateral.LengthSquared();
        float sineSquared = 1f - cosine * cosine;
        if (lateralSquared * cosine * cosine <= sineSquared * axial * axial)
            return false;
        if (sineSquared <= 0f)
            return false;

        Vector3 normal = direction + lateral * (cosine / MathF.Sqrt(lateralSquared * sineSquared));
        return Vector3.Dot(delta, normal) >= Vector3.Dot(halfSize, Vector3.Abs(normal));
    }

    private static bool IntersectsRegion(GfxLightRegion region, Vector3 delta, Vector3 halfSize, float radius)
    {
        if (region.HullCount == 0)
            return true;
        if (region.HullCount < 0 || region.Hulls.Count != region.HullCount)
            return false;

        float x = delta.X, y = delta.Y, z = delta.Z;
        float hx = halfSize.X, hy = halfSize.Y, hz = halfSize.Z;
        ReadOnlySpan<float> centers = [x, y, z, x + y, x - y, x + z, x - z, y + z, y - z];
        ReadOnlySpan<float> extents = [hx, hy, hz, hx + hy, hx + hy, hx + hz, hx + hz, hy + hz, hy + hz];
        for (int i = 0; i < region.HullCount; i++)
        {
            GfxLightRegionHull hull = region.Hulls[i];
            if (IntersectsHull(hull, delta, halfSize, radius, centers, extents))
                return true;
        }
        return false;
    }

    private static bool IntersectsHull(
        GfxLightRegionHull hull, Vector3 delta, Vector3 halfSize, float radius,
        ReadOnlySpan<float> centers, ReadOnlySpan<float> extents)
    {
        if (hull.KdopMidPoint.Count != centers.Length || hull.KdopHalfSize.Count != centers.Length ||
            hull.AxisCount != (uint)hull.Axes.Count)
            return false;

        for (int i = 0; i < centers.Length; i++)
        {
            if (MathF.Abs(centers[i] - hull.KdopMidPoint[i]) >=
                radius + extents[i] + hull.KdopHalfSize[i])
                return false;
        }

        for (int i = 0; i < hull.Axes.Count; i++)
        {
            GfxLightRegionAxis axis = hull.Axes[i];
            if (axis.Dir.Count != 3)
                return false;

            var direction = new Vector3(axis.Dir[0], axis.Dir[1], axis.Dir[2]);
            if (MathF.Abs(Vector3.Dot(delta, direction) - axis.MidPoint) >=
                radius + Vector3.Dot(halfSize, Vector3.Abs(direction)) + axis.HalfSize)
                return false;
        }
        return true;
    }
}
