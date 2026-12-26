using System.Numerics;
using IW4.Game.Assets.Fx;
using IW4.Render.Collision;

namespace IW4.Render.EditorPreview;

internal static class FxSparkFountainGeometry
{
    private const int SparksPerCluster = 64;
    private const int MaximumClusters = 16;
    private const int VerticesPerSpark = 18;
    private const float FirstTraceStartMilliseconds = 10f;
    private const float FirstTraceEndMilliseconds = 20f;
    private const float TraceEndGrowth = 3f;
    private const float MaximumTraceMilliseconds = 5_000f;

    internal static int AppendTriangles(FxElemDef element, uint seed, float ageMilliseconds,
        Vector3 eye, Vector3 origin, Matrix4x4 orientation,
        Vector4 color, Vector2 size, MapCollisionWorld? collisionWorld, int vertexBudget,
        List<FxPreviewVertex> vertices)
    {
        FxSparkFountainDef? fountain = element.Extended?.SparkFountainDef;
        if (fountain is null || fountain.SparkCount <= 0 || fountain.LoopTime <= 0 ||
            fountain.SparkSpacing < 0 || size.X <= 0 || color.W <= 0 ||
            !float.IsFinite(ageMilliseconds))
            return 0;

        // default_mp.elf 0x15A29C-0x15A2B8 caps the sixty-four-spark clusters
        // at sixteen. 0x157DC0 emits eight vertices and eighteen indices per spark.
        long clusterCount = Math.Min(MaximumClusters,
            ((long)fountain.SparkCount + SparksPerCluster - 1) / SparksPerCluster);
        long capacity = clusterCount * SparksPerCluster;
        int limit = (int)Math.Min(capacity, Math.Max(0, vertexBudget / VerticesPerSpark));
        float fountainTime = BoostedTime(ageMilliseconds, fountain, out float boostScale);
        fountainTime -= MathF.Floor(fountainTime / fountain.LoopTime) * fountain.LoopTime;
        if (fountainTime == 0 && ageMilliseconds > 0) fountainTime = fountain.LoopTime;
        float trailDuration = fountain.SparkLength * boostScale;
        if (trailDuration <= 0 || !float.IsFinite(trailDuration)) return 0;

        int before = vertices.Count;
        Span<float> bounceTimes = stackalloc float[4];
        Span<Vector3> bouncePositions = stackalloc Vector3[4];
        Span<Vector3> bounceVelocities = stackalloc Vector3[4];
        Span<Vector3> points = stackalloc Vector3[4];
        Span<float> fractions = stackalloc float[4];
        for (int sparkIndex = 0; sparkIndex < limit; sparkIndex++)
        {
            float headTime = fountainTime - sparkIndex * fountain.SparkSpacing;
            if (headTime <= 0) break;
            float tailTime = Math.Max(0, headTime - trailDuration);
            Vector3 direction = InitialDirection(seed, sparkIndex, orientation, fountain.VelConeFrac);
            float speed = float.Lerp(fountain.VelMin, fountain.VelMax,
                Random(seed, sparkIndex, 3));
            Vector3 velocity = direction * speed;
            int bounceCount = TraceSpark(fountain, element.Flags.FountainDisablesCollision
                ? null : collisionWorld, seed, sparkIndex, origin, velocity, headTime,
                bounceTimes, bouncePositions, bounceVelocities);

            int tailSegment = SegmentAt(tailTime, bounceCount, bounceTimes);
            int headSegment = SegmentAt(headTime, bounceCount, bounceTimes);
            if (tailSegment == headSegment)
            {
                for (int point = 0; point < points.Length; point++)
                    fractions[point] = point / 3f;
            }
            else
            {
                // 0x157DC0 places the two inner vertices around a bounce and
                // advances their V coordinates by the actual elapsed portion.
                float impactFraction = (bounceTimes[headSegment] - tailTime) /
                    (headTime - tailTime);
                fractions[0] = 0;
                fractions[1] = impactFraction * 0.5f;
                fractions[2] = impactFraction;
                fractions[3] = 1;
            }
            for (int point = 0; point < points.Length; point++)
            {
                float time = float.Lerp(tailTime, headTime, fractions[point]);
                points[point] = PositionAt(time, fountain.Gravity, bounceCount,
                    bounceTimes, bouncePositions, bounceVelocities);
            }
            AppendSpark(points, fractions, eye, size.X * 0.5f, color, element.Atlas,
                sparkIndex, vertices);
        }
        return vertices.Count - before;
    }

    private static float BoostedTime(float age, FxSparkFountainDef fountain, out float scale)
    {
        if (fountain.BoostTime <= 0)
        {
            scale = 1;
            return age;
        }

        // default_mp.elf 0x157708 eases the initial boost through a quarter sine wave.
        float boostedAge = Math.Min(age, fountain.BoostTime);
        float phase = boostedAge * (MathF.PI / 2) / fountain.BoostTime;
        scale = 1 + fountain.BoostFactor * (1 - MathF.Sin(phase));
        return age + boostedAge * fountain.BoostFactor +
            (MathF.Cos(phase) - 1) * fountain.BoostTime * fountain.BoostFactor *
            (2 / MathF.PI);
    }

    private static int TraceSpark(FxSparkFountainDef fountain, MapCollisionWorld? collisionWorld,
        uint seed, int sparkIndex, Vector3 origin, Vector3 velocity, float headTime,
        Span<float> times, Span<Vector3> positions, Span<Vector3> velocities)
    {
        times[0] = 0;
        positions[0] = origin;
        velocities[0] = velocity;
        int count = 1;
        if (collisionWorld is null) return count;

        float horizon = Math.Min(headTime, MaximumTraceMilliseconds);
        float segmentTime = 0;
        float traceStart = FirstTraceStartMilliseconds;
        float traceEnd = FirstTraceEndMilliseconds;
        while (traceStart < horizon && count < times.Length)
        {
            float endTime = Math.Min(traceEnd, horizon);
            Vector3 start = PositionAt(traceStart, fountain.Gravity, count,
                times, positions, velocities);
            Vector3 end = PositionAt(endTime, fountain.Gravity, count,
                times, positions, velocities);
            if (!collisionWorld.TraceFountain(start, end, out MapCollisionHit hit))
            {
                traceStart = endTime;
                traceEnd = segmentTime + (traceEnd - segmentTime) * TraceEndGrowth;
                continue;
            }

            float fraction = Math.Clamp(hit.Fraction, 0, 1);
            if (hit.StartSolid || fraction <= 0)
                return count;
            float impactTime = float.Lerp(traceStart, endTime, fraction);
            Vector3 impact = Vector3.Lerp(start, end, fraction);
            Vector3 impactVelocity = velocities[count - 1] +
                Vector3.UnitZ * (fountain.Gravity * (impactTime - times[count - 1]));
            Vector3 normal = VaryDirection(hit.Normal, fountain.BounceRand,
                seed, sparkIndex, 3 * count + 4);
            if (normal == Vector3.Zero) return count;
            times[count] = impactTime;
            positions[count] = impact;
            velocities[count] = Vector3.Reflect(impactVelocity, normal) * fountain.BounceFrac;
            count++;
            segmentTime = impactTime;
            traceStart = segmentTime + FirstTraceStartMilliseconds;
            traceEnd = segmentTime + FirstTraceEndMilliseconds;
        }
        return count;
    }

    private static Vector3 PositionAt(float time, float gravity, int count,
        ReadOnlySpan<float> times, ReadOnlySpan<Vector3> positions,
        ReadOnlySpan<Vector3> velocities)
    {
        int segment = SegmentAt(time, count, times);
        float elapsed = Math.Max(0, time - times[segment]);
        return positions[segment] + velocities[segment] * elapsed +
            Vector3.UnitZ * (gravity * elapsed * elapsed * 0.5f);
    }

    private static int SegmentAt(float time, int count, ReadOnlySpan<float> times)
    {
        int segment = count - 1;
        while (segment > 0 && time < times[segment]) segment--;
        return segment;
    }

    private static Vector3 InitialDirection(uint seed, int index,
        Matrix4x4 orientation, float coneFraction)
    {
        Vector3 axis = Vector3.TransformNormal(Vector3.UnitX, orientation);
        axis = Normalize(axis);
        if (axis == Vector3.Zero) axis = Vector3.UnitX;
        return VaryDirection(axis, coneFraction, seed, index, 0);
    }

    private static Vector3 VaryDirection(Vector3 axis, float fraction, uint seed, int index, int channel)
    {
        Vector3 value = new(
            Random(seed, index, channel) * 2 - 1,
            Random(seed, index, channel + 1) * 2 - 1,
            Random(seed, index, channel + 2) * 2 - 1);
        Vector3 random = Normalize(value);
        if (Vector3.Dot(random, axis) < 0) random = -random;
        return Normalize(axis * (1 - fraction) + random * fraction);
    }

    private static float Random(uint seed, int index, int channel) =>
        (FxPreviewRandom.Mix(seed ^ ((uint)(index + 1) * 0x9e3779b9u) ^
            ((uint)(channel + 1) * 0x85ebca6bu)) >> 8) * (1f / 16777216f);

    private static Vector3 Normalize(Vector3 vector) =>
        vector.LengthSquared() > 1e-12f ? Vector3.Normalize(vector) : Vector3.Zero;

    private static void AppendSpark(ReadOnlySpan<Vector3> points, ReadOnlySpan<float> fractions,
        Vector3 eye,
        float halfWidth, Vector4 color, FxElemAtlas atlas, int index,
        List<FxPreviewVertex> vertices)
    {
        if ((points[3] - points[0]).LengthSquared() <= 1e-8f) return;
        Vector4 uv = FxSpritePreview.AtlasUv(atlas, index);
        Span<FxPreviewVertex> strip = stackalloc FxPreviewVertex[8];
        for (int point = 0; point < points.Length; point++)
        {
            Vector3 tangent = point == 3 ? points[3] - points[2] :
                points[point + 1] - points[point];
            Vector3 view = eye - points[point];
            Vector3 right = Normalize(Vector3.Cross(tangent, view));
            if (right == Vector3.Zero)
                right = Normalize(Vector3.Cross(tangent, Vector3.UnitZ));
            if (right == Vector3.Zero) right = Vector3.UnitX;
            Vector3 normal = Normalize(view);
            if (normal == Vector3.Zero) normal = Vector3.UnitY;
            Vector3 cap = Normalize(Vector3.Cross(view, right)) * halfWidth;
            Vector3 center = points[point] + (point == 0 ? -cap : point == 3 ? cap : Vector3.Zero);
            Vector3 side = right * halfWidth;
            float v = float.Lerp(uv.Y, uv.W, fractions[point]);
            strip[point * 2] = new FxPreviewVertex(center - side, normal,
                new Vector2(uv.X, v), color, right, hasTangent: true);
            strip[point * 2 + 1] = new FxPreviewVertex(center + side, normal,
                new Vector2(uv.Z, v), color, right, hasTangent: true);
        }
        foreach (ushort vertexIndex in FxCloudGeometry.Indices(spark: true))
            vertices.Add(strip[vertexIndex]);
    }
}
