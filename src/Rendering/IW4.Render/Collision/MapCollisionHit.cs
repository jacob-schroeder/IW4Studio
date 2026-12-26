using System.Numerics;
using IW4.Game.Assets.ColMap;

namespace IW4.Render.Collision;

internal readonly record struct MapCollisionHit(
    float Fraction, Vector3 Normal, bool StartSolid,
    CollisionSurfaceFlags SurfaceFlags);
