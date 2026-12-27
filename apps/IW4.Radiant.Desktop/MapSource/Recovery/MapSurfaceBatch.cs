using System.Numerics;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

// Indices are local to one entity and material. A triangle is consumed only
// when its replacement has been accepted by the source geometry rules.
internal sealed class MapSurfaceBatch(string material, MapSurfaceVertex[] vertices, int[] indices,
    MaterialWorldVertexFormat format)
{
    internal string Material { get; } = material;
    internal MaterialWorldVertexFormat Format { get; } = format;
    internal bool HasExtraLayers => Format != MaterialWorldVertexFormat.MTL_WORLDVERT_TEX_1_NRM_1;
    internal MapSurfaceVertex[] Vertices { get; } = vertices;
    internal int[] Indices { get; } = indices;
    internal bool[] Used { get; } = new bool[indices.Length / 3];
    internal bool[] Collision { get; } = new bool[indices.Length / 3];

    internal MapSurfaceVertex Corner(int triangle, int corner) => Vertices[Indices[triangle * 3 + corner]];

    internal int MatchCollision(TerrainCollisionRecovery? terrain)
    {
        int skipped = 0;
        for (int i = 0; i < Used.Length; i++)
        {
            Vector3 a = Corner(i, 0).Position;
            Vector3 b = Corner(i, 1).Position;
            Vector3 c = Corner(i, 2).Position;
            if (Vector3.Cross(b - a, c - a).LengthSquared() <= 1e-8f)
            {
                Used[i] = true;
                skipped++;
            }
            else Collision[i] = terrain is not null && terrain.Match(a, b, c);
        }
        return skipped;
    }
}
