using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class BrushHullRecovery
{
    internal static MapBrush? CreateTrigger(Vector3 center, Vector3 halfSize, IReadOnlyList<BrushHullPlane> slabs,
        string material, Matrix4x4 world, out double planeOffset, out float inset)
    {
        inset = 0;
        MapBrush? brush = Build(halfSize, slabs, out planeOffset);
        if (brush is not null || slabs.Count == 0) return brush;

        // Tight trigger bounds can graze the edge of a sloping slab. Keep the
        // slab directions and try successively larger inward trims. Limit the
        // approximation to a quarter unit and never trim away a thin volume.
        ReadOnlySpan<Vector3> axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One];
        for (inset = 1f / 16; inset <= 0.25f; inset *= 2)
        foreach (Vector3 axis in axes)
        {
            Vector3 extent = halfSize - axis * inset;
            if (extent.X <= 0 || extent.Y <= 0 || extent.Z <= 0) continue;
            brush = Build(extent, slabs, out planeOffset);
            if (brush is not null) return brush;
        }

        // The sliver may instead be between two non-axial faces. Change only
        // one supporting plane, leaving the opposing face and bounds intact.
        BrushHullPlane[] clipped = slabs.ToArray();
        for (inset = 1f / 16; inset <= 0.25f; inset *= 2)
        for (int face = 0; face < clipped.Length; face++)
        {
            BrushHullPlane plane = slabs[face];
            clipped[face] = plane with { Distance = plane.Distance - inset };
            brush = Build(halfSize, clipped, out planeOffset);
            if (brush is not null) return brush;
            clipped[face] = plane;
        }
        inset = 0;
        return null;

        MapBrush? Build(Vector3 extent, IReadOnlyList<BrushHullPlane> planes, out double offset) =>
            Create(center - extent, center + extent, planes, _ => (material, false), world, out offset, out _);
    }

    internal static MapBrush? Create(Vector3 min, Vector3 max, IReadOnlyList<BrushHullPlane> additionalPlanes,
        Func<int, (string Material, bool HasWinding)> axialSurface, Matrix4x4 world,
        out double planeOffset, out Vector3[][] shell)
    {
        planeOffset = 0;
        shell = [];
        if (!BrushGeometry.IsFinite(min) || !BrushGeometry.IsFinite(max) ||
            min.X > max.X || min.Y > max.Y || min.Z > max.Z) return null;

        // cbrush_t stores axial materials and edge counts as min XYZ, then max XYZ.
        Vector3[] normals = [-Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        var planes = new Dictionary<Vector3, BrushHullPlane>(6 + additionalPlanes.Count);
        for (int axis = 0; axis < normals.Length; axis++)
        {
            Vector3 normal = normals[axis];
            var (material, hasWinding) = axialSurface(axis);
            planes.Add(normal, new(normal, axis < 3 ? -min[axis] : max[axis - 3], material, hasWinding));
        }
        foreach (var (normal, distance, material, hasWinding) in additionalPlanes)
        {
            double length = Math.Sqrt(BrushGeometry.Dot(normal, normal));
            if (length <= 0 || !double.IsFinite(length) || !double.IsFinite(distance)) return null;
            Vector3 unit = new((float)(normal.X / length), (float)(normal.Y / length), (float)(normal.Z / length));
            double offset = distance / length;
            if (!planes.TryGetValue(unit, out BrushHullPlane existing) || offset < existing.Distance ||
                offset == existing.Distance && hasWinding)
                planes[unit] = new(unit, offset, material, hasWinding);
        }

        Vector3 center = min * 0.5f + max * 0.5f;
        float span = MathF.Max(Vector3.Distance(min, max), 1);
        if (!float.IsFinite(span)) return null;
        BrushHullPlane[] constraints = planes.Values.ToArray();
        MapBrush? brush = CreateSolid(constraints, center, span, out planeOffset);
        if (world != Matrix4x4.Identity && brush is not null)
        {
            try { brush.Transform(world, textureLock: false); }
            catch (ArgumentException)
            {
                // At campaign distances, rounding three transformed face points can open
                // a thin hull. Transform the rigid planes and solve again in world space.
                var transformed = new BrushHullPlane[constraints.Length];
                for (int index = 0; index < constraints.Length; index++)
                {
                    BrushHullPlane plane = constraints[index];
                    Vector3 normal = Vector3.TransformNormal(plane.Normal, world);
                    double distance = plane.Distance + BrushGeometry.Dot(normal, world.Translation);
                    transformed[index] = plane with { Normal = normal, Distance = distance };
                }
                brush = CreateSolid(transformed, Vector3.Transform(center, world), span, out planeOffset);
            }
        }
        if (brush is not null) return brush;

        // Collision mesh fallback consumes model-local points.
        var local = LocalPlanes(constraints, center);
        shell = Enumerable.Range(0, local.Count).Select(face => GetWinding(local, face, span, 0))
            .Where(points => points.Count >= 3)
            .Select(points => points.Select(point => point + center).ToArray()).ToArray();
        return null;
    }

    private static MapBrush? CreateSolid(BrushHullPlane[] constraints, Vector3 center, float span, out double planeOffset)
    {
        planeOffset = 0;
        BrushHullPlane[] nativeFaces = constraints.Where(plane => plane.HasNativeWinding).ToArray();
        MapBrush? native = BuildBrush(nativeFaces, constraints, center);
        if (native is not null) return native;

        MapBrush? complete = BuildBrush(constraints, constraints, center);
        if (complete is not null) return complete;

        MapBrush? simplified = BuildWindingBrush(constraints, constraints, center, span);
        if (simplified is not null) return simplified;

        // Near-coincident bevels and zero-thickness slabs can collapse under
        // Radiant's point welding. Preserve normals and constrain every vertex
        // against the original hull, even on the final 1/16-unit inset.
        double margin = BrushGeometry.PlaneTolerance * 0.75;
        foreach (double offset in new[] { -margin, margin, -1.0 / 16 })
        {
            BrushHullPlane[] shifted = constraints.Select(plane => plane with { Distance = plane.Distance + offset }).ToArray();
            MapBrush? adjusted = BuildWindingBrush(shifted, constraints, center, span);
            if (adjusted is null) continue;
            planeOffset = offset;
            return adjusted;
        }

        return null;
    }

    private static List<BrushHullPlane> LocalPlanes(BrushHullPlane[] planes, Vector3 center) =>
        planes.Select(plane => plane with { Distance = plane.Distance - BrushGeometry.Dot(plane.Normal, center) }).ToList();

    private static MapBrush? BuildWindingBrush(BrushHullPlane[] planes, BrushHullPlane[] constraints, Vector3 center, float span)
    {
        // Tight collision bounds and bevels can support an edge or a corner without
        // defining a face. Find the actual windings before applying editor tolerances.
        var local = LocalPlanes(planes, center);
        var active = planes.ToList();
        for (int face = planes.Length - 1; face >= 0; face--)
        {
            if (HasWinding(local, face, span)) continue;
            local.RemoveAt(face);
            active.RemoveAt(face);
        }
        MapBrush? brush = BuildBrush(active, constraints, center);
        if (brush is not null) return brush;

        // A sliver plane is dispensable if the other planes close the volume
        // before reaching a parallel slice just inside the editor's tolerance.
        double sliceOffset = BrushGeometry.PlaneTolerance * 0.9;
        for (int face = active.Count - 1; face >= 0 && active.Count > 4; face--)
        {
            if (GetWinding(local, face, span, sliceOffset).Count > 0) continue;
            local.RemoveAt(face);
            active.RemoveAt(face);
            brush = BuildBrush(active, constraints, center);
            if (brush is not null) return brush;
        }
        return null;
    }

    private static MapBrush? BuildBrush(IReadOnlyList<BrushHullPlane> faces, IReadOnlyList<BrushHullPlane> constraints,
        Vector3 center)
    {
        if (faces.Count < 4) return null;
        var brush = new MapBrush();
        foreach (var (normal, distance, material, _) in faces)
        {
            Vector3 point = center + normal * (float)(distance - BrushGeometry.Dot(normal, center));
            brush.Faces.Add(CreateFace(point, normal, material));
        }
        try { BrushGeometry.Validate(brush); }
        catch (ArgumentException) { return null; }

        foreach (MapPolygon polygon in brush.GetPolygons())
        foreach (Vector3 vertex in polygon.Vertices)
        foreach (var (normal, distance, _, _) in constraints)
            if (BrushGeometry.Dot(normal, vertex) > distance + BrushGeometry.PlaneTolerance) return null;
        return brush;
    }

    private static List<Vector3> GetWinding(IReadOnlyList<BrushHullPlane> planes, int face, float span, double offset)
    {
        var (normal, distance, _, _) = planes[face];
        var (u, v) = InPlaneAxes(normal);
        Vector3 center = normal * (float)(distance + offset);
        u *= span;
        v *= span;
        List<Vector3> winding = [center - u - v, center + u - v, center + u + v, center - u + v];
        for (int side = 0; side < planes.Count && winding.Count > 0; side++)
            if (side != face) winding = Clip(winding, planes[side]);
        return winding;
    }

    private static bool HasWinding(IReadOnlyList<BrushHullPlane> planes, int face, float span)
    {
        var winding = GetWinding(planes, face, span, 0);
        if (winding.Count < 3) return false;

        Vector3 start = winding[0];
        Vector3 edge = winding.MaxBy(point => Vector3.DistanceSquared(point, start)) - start;
        const float minSizeSquared = BrushGeometry.PointTolerance * BrushGeometry.PointTolerance;
        if (edge.LengthSquared() < minSizeSquared) return false;
        Vector3 axis = Vector3.Normalize(edge);
        return winding.Any(point => Vector3.Cross(point - start, axis).LengthSquared() >= minSizeSquared);
    }

    internal static List<Vector3> Clip(List<Vector3> winding, BrushHullPlane plane)
    {
        const double epsilon = 0.00001;
        var clipped = new List<Vector3>(winding.Count + 1);
        Vector3 previous = winding[^1];
        double previousDistance = BrushGeometry.Dot(plane.Normal, previous) - plane.Distance - epsilon;
        foreach (Vector3 point in winding)
        {
            double distance = BrushGeometry.Dot(plane.Normal, point) - plane.Distance - epsilon;
            if ((previousDistance > 0) != (distance > 0))
                clipped.Add(Vector3.Lerp(previous, point, (float)(previousDistance / (previousDistance - distance))));
            if (distance <= 0) clipped.Add(point);
            previous = point;
            previousDistance = distance;
        }
        return clipped;
    }

    internal static MapFace CreateFace(Vector3 point, Vector3 normal, string material)
    {
        const float planePointSpacing = 128;
        var (u, v) = InPlaneAxes(normal);
        return new MapFace
        {
            A = point, B = point + u * planePointSpacing, C = point + v * planePointSpacing, Material = material
        };
    }

    private static (Vector3 U, Vector3 V) InPlaneAxes(Vector3 normal)
    {
        Vector3 axis = MathF.Abs(normal.X) < 0.5f ? Vector3.UnitX : Vector3.UnitY;
        Vector3 u = Vector3.Normalize(Vector3.Cross(axis, normal));
        return (u, Vector3.Cross(u, normal));
    }
}
