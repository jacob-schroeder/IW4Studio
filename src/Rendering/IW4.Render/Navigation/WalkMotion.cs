using System.Numerics;
using IW4.Render.Collision;

namespace IW4.Render.Navigation;

// The unstepped and stepped paths start from the same position and velocity.
internal readonly record struct WalkMotion(Vector3 Feet, Vector3 Velocity)
{
    internal const float StepHeight = 18f;
    private const float GroundFollow = 9f;
    private const float Skin = 0.03125f;
    // TU1.14 0x1D3898 and 0x1D4C58 set trace +42 from normal.Z >= 0.7.
    private const float WalkableZ = 0.7f;

    internal static bool TryLand(MapCollisionWorld world, Vector3 start, float distance, float height,
        out Vector3 feet, out MapCollisionHit ground)
    {
        ground = world.TracePlayer(start, start - Vector3.UnitZ * distance, height);
        feet = start;
        if (ground.StartSolid || ground.Fraction >= 1 || ground.Normal.Z < WalkableZ)
            return false;

        feet.Z -= distance * ground.Fraction - Skin / ground.Normal.Z;
        return true;
    }

    internal WalkMotion Move(MapCollisionWorld world, float seconds, Vector3 ground, float height,
        out MapCollisionHit nextGround)
    {
        // TU1.14 0x2A3F0 compares travel along the original horizontal velocity.
        WalkMotion direct = Slide(world, seconds, ground, height, out bool blocked);
        bool grounded = ground != Vector3.Zero;
        if (grounded && blocked && TryStep(world, seconds, direct, height, out WalkMotion stepped, out nextGround))
            return stepped;

        nextGround = default;
        if (!TryLand(world, direct.Feet, grounded ? GroundFollow : 0.25f, height, out Vector3 feet, out var hit))
            return direct;

        // Ground trace at 0x24404-0x24448 rejects a player leaving the plane.
        if (direct.Velocity.Z > 0 && Vector3.Dot(direct.Velocity, hit.Normal) > 10)
            return direct;

        nextGround = hit;
        // Snapping the last fraction of a fall must not convert drop speed into forward speed.
        Vector3 velocity = grounded ? direct.Velocity : direct.Velocity with { Z = 0 };
        return new WalkMotion(feet, AlongGround(velocity, hit.Normal));
    }

    private bool TryStep(MapCollisionWorld world, float seconds, WalkMotion direct, float hullHeight,
        out WalkMotion stepped, out MapCollisionHit ground)
    {
        stepped = default;
        ground = default;
        // 0x2A998 traces one unit beyond the step and reserves it for headroom.
        MapCollisionHit up = world.TracePlayer(Feet, Feet + Vector3.UnitZ * (StepHeight + 1), hullHeight);
        float rise = (StepHeight + 1) * up.Fraction - 1;
        if (up.StartSolid || rise < 1)
            return false;

        var raised = new WalkMotion(Feet + Vector3.UnitZ * rise, Velocity);
        WalkMotion across = raised.Slide(world, seconds, Vector3.Zero, hullHeight, out _);
        if (!TryLand(world, across.Feet, rise + GroundFollow, hullHeight, out Vector3 landing, out ground))
            return false;

        Vector3 horizontal = Velocity with { Z = 0 };
        if (Vector3.Dot(landing - direct.Feet, horizontal) <= 0.001f)
            return false;

        float height = MathF.Abs(landing.Z - Feet.Z);
        float scale = height > 0.5f ? 1 - 0.8f * MathF.Min(1, height / StepHeight) : 1;
        stepped = new WalkMotion(landing, AlongGround(across.Velocity, ground.Normal) * scale);
        return true;
    }

    // 0x29A98 sweeps the remaining time up to four times, retaining contact planes.
    private WalkMotion Slide(MapCollisionWorld world, float seconds, Vector3 ground, float height, out bool blocked)
    {
        Vector3 feet = Feet;
        Vector3 velocity = Velocity;
        Span<Vector3> planes = stackalloc Vector3[5];
        int count = 0;
        if (ground != Vector3.Zero)
            planes[count++] = ground;

        blocked = false;
        for (int bump = 0; bump < 4 && velocity.LengthSquared() > 0.0001f; bump++)
        {
            Vector3 delta = velocity * seconds;
            MapCollisionHit hit = world.TracePlayer(feet, feet + delta, height);
            if (hit.StartSolid)
                return new WalkMotion(feet, Vector3.Zero);
            if (hit.Fraction >= 1)
                return new WalkMotion(feet + delta, velocity);

            // Leave enough clearance that a tangent sweep does not start inside the plane.
            float approach = -Vector3.Dot(delta, hit.Normal);
            float travel = approach > 0 ? MathF.Max(0, hit.Fraction - Skin / approach) : 0;
            feet += delta * travel;
            blocked |= hit.Normal.Z < WalkableZ;
            seconds *= 1 - travel;
            planes[count++] = hit.Normal;
            velocity = ClipVelocity(velocity, planes[..count]);
        }
        return new WalkMotion(feet, velocity);
    }

    private static Vector3 ClipVelocity(Vector3 velocity, ReadOnlySpan<Vector3> planes)
    {
        Vector3 normal = planes[^1];
        Vector3 clipped = velocity - normal * Vector3.Dot(velocity, normal);
        for (int i = 0; i < planes.Length - 1; i++)
        {
            if (Vector3.Dot(clipped, planes[i]) >= -0.001f)
                continue;

            // At an inside corner only motion along the crease remains possible.
            Vector3 crease = Vector3.Cross(normal, planes[i]);
            float lengthSquared = crease.LengthSquared();
            if (lengthSquared < 1e-8f)
                return Vector3.Zero;
            clipped = crease * (Vector3.Dot(velocity, crease) / lengthSquared);
            foreach (Vector3 plane in planes)
                if (Vector3.Dot(clipped, plane) < -0.001f)
                    return Vector3.Zero;
            break;
        }
        return clipped;
    }

    internal static Vector3 AlongGround(Vector3 velocity, Vector3 normal)
    {
        // Preserve the horizontal heading on ramps (0x28D6C -> 0x265F0).
        Vector3 tangent = velocity with { Z = -(velocity.X * normal.X + velocity.Y * normal.Y) / normal.Z };
        float length = tangent.Length();
        return length > 0 ? tangent * (velocity.Length() / length) : Vector3.Zero;
    }
}
