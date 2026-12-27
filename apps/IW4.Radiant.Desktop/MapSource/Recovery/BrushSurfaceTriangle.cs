using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal readonly record struct BrushSurfaceTriangle(MapSurfaceBatch Batch, int Index, Vector3 Normal, float Area)
{
    internal Vector3 Point(int corner) => Batch.Corner(Index, corner % 3).Position;

    internal bool HasEdgeOnPlane(Vector3 normal, Vector3 origin)
    {
        int onPlane = 0;
        for (int i = 0; i < 3; i++)
            if (Math.Abs(BrushGeometry.Dot(normal, Point(i) - origin)) <= BrushGeometry.PointTolerance) onPlane++;
        return onPlane >= 2;
    }

    internal bool OnPlane(Vector3 normal, Vector3 origin)
    {
        if (Vector3.Dot(Normal, normal) < 0.9999f) return false;
        for (int i = 0; i < 3; i++)
            if (Math.Abs(BrushGeometry.Dot(normal, Point(i) - origin)) > BrushGeometry.PointTolerance) return false;
        return true;
    }

    internal static IEnumerable<BrushSurfaceTriangle> Candidates(MapSurfaceBatch batch)
    {
        // One brush projection cannot describe the independent texture layers.
        if (batch.HasExtraLayers) yield break;
        for (int i = 0; i < batch.Used.Length; i++)
        {
            // Matched terrain triangles carry surface collision. Converting them
            // to a filled solid would change the collision inside the volume.
            if (batch.Used[i] || batch.Collision[i]) continue;
            var a = batch.Corner(i, 0);
            var b = batch.Corner(i, 1);
            var c = batch.Corner(i, 2);
            if (a.Color != Vector4.One || b.Color != Vector4.One || c.Color != Vector4.One) continue;
            Vector3 cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            float length = cross.Length();
            Vector3 normal = cross / length;
            if (a.Follows(normal) && b.Follows(normal) && c.Follows(normal))
                yield return new BrushSurfaceTriangle(batch, i, normal, length * 0.5f);
        }
    }
}
