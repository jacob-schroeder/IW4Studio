using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using IW4.Game.Assets.Fx;
using IW4.Game.Math;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxTrailSection(
    Vector3 Center, Vector3 Right, Vector3 Up, float U, Vector2 Size, float Rotation, Vector4 Color)
{
    // default_mp.elf 0x133CA8 writes a constant packed tangent to every trail vertex.
    private static readonly Vector3 Tangent = new PackedSigned11_11_10(0x3ff).DecodeRsxNormalized();

    internal static bool IsValid([NotNullWhen(true)] FxTrailDef? trail) =>
        trail is { VertCount: > 0, IndCount: > 0, RepeatDist: > 0 } &&
        trail.VertCount == trail.Verts.Count && trail.IndCount == trail.Inds.Count &&
        trail.IndCount % 2 == 0 && trail.Inds.All(index => index < trail.VertCount) &&
        float.IsFinite(trail.InvSplitDist) && trail.InvSplitDist >= 0 &&
        float.IsFinite(trail.InvSplitTime) && trail.InvSplitTime >= 0 &&
        trail.Verts.All(vertex => float.IsFinite(vertex.Pos0) && float.IsFinite(vertex.Pos1) &&
            float.IsFinite(vertex.Normal0) && float.IsFinite(vertex.Normal1) && float.IsFinite(vertex.TexCoord));

    // 0x136034-0x1360B4 and 0x136458-0x1364D0 retain the authored frame on a vertical or zero step.
    internal FxTrailSection OrientAlong(Vector3 delta)
    {
        Vector3 right = Vector3.Cross(delta, Vector3.UnitZ);
        if (right.LengthSquared() == 0) return this;
        right = Vector3.Normalize(right);
        return this with { Right = right, Up = Vector3.Normalize(Vector3.Cross(right, delta)) };
    }

    // 0x13632C-0x136434 clips the oldest segment at the lifetime boundary.
    // The outgoing sample supplies the visual values, only its frame and U move.
    internal FxTrailSection ClipTo(in FxTrailSection next, float fraction) => this with
    {
        Center = Vector3.Lerp(Center, next.Center, fraction),
        Right = Vector3.Lerp(Right, next.Right, fraction),
        Up = Vector3.Lerp(Up, next.Up, fraction),
        U = float.Lerp(U, next.U, fraction)
    };

    internal void AppendSegment(FxTrailDef trail, in FxTrailSection next, List<FxPreviewVertex> output)
    {
        // 0x136268-0x1362DC joins each authored edge to the same edge on the next section.
        for (int i = 0; i < trail.IndCount; i += 2)
        {
            FxTrailVertex a = trail.Verts[trail.Inds[i]];
            FxTrailVertex b = trail.Verts[trail.Inds[i + 1]];
            FxPreviewVertex firstB = Vertex(b);
            FxPreviewVertex nextA = next.Vertex(a);
            output.Add(Vertex(a));
            output.Add(firstB);
            output.Add(nextA);
            output.Add(next.Vertex(b));
            output.Add(nextA);
            output.Add(firstB);
        }
    }

    // The second axis has the opposite sign to the sprite corner basis (0x133A18-0x133AAC).
    internal FxTrailSection Rotate()
    {
        var (sin, cos) = MathF.SinCos(Rotation);
        return this with { Right = Right * cos + Up * sin, Up = Right * sin - Up * cos };
    }

    private FxPreviewVertex Vertex(FxTrailVertex vertex)
    {
        Vector3 position = Center + Right * (vertex.Pos0 * Size.X) + Up * (vertex.Pos1 * Size.Y);
        Vector3 normal = Right * vertex.Normal0 + Up * vertex.Normal1;
        return new FxPreviewVertex(position, normal, new Vector2(U, vertex.TexCoord), Color,
            Tangent, hasTangent: true);
    }
}
