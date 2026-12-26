using System.Numerics;

namespace IW4.Render.Collision;

internal readonly record struct MapCollisionNode(
    Vector3 Min, Vector3 Max, int Start, int Count, int Left, int Right);
