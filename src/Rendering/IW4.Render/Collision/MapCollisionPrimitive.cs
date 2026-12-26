using System.Numerics;
using IW4.Game.Assets.ColMap;

namespace IW4.Render.Collision;

internal readonly record struct MapCollisionPrimitive(
    MapCollisionKind Kind, int Index, uint Contents, Vector3 Min, Vector3 Max,
    CollisionSurfaceFlags SurfaceFlags);
