using System.Numerics;
using IW4.Game.Assets.Fx;
using static IW4.Render.EditorPreview.FxPreviewRandom;

namespace IW4.Render.EditorPreview;

internal readonly record struct FxParticleMotion(
    FxElemDef Element, uint Seed, float Life, Vector3 Origin, Matrix4x4 Orientation, FxModelBody? Body = null)
{
    // default_mp.elf 0x1609C0 integrates gravity in seconds. Velocity graphs
    // store displacement per millisecond, converted by 0x163BE0 at contact.
    // phys_gravity defaults to -800 at 0x2B43C4. Physics models receive
    // their authored velocity once when the engine allocates the body.
    private float Gravity => Body is null
        ? SampleRange(Element.Gravity.Base, Element.Gravity.Amplitude, Random(Seed, 15)) * 800f : 800f;

    internal Vector3 Position(float age)
    {
        if (Body is not null)
            return Origin + SampleVelocity(Element, 0, Seed, Orientation) * age -
                Vector3.UnitZ * (0.5f * Gravity * age * age * 0.000001f);
        float fraction = age / Life;
        Vector3 local = SampleDisplacement(Element, fraction, Life, Seed, world: false);
        Vector3 world = SampleDisplacement(Element, fraction, Life, Seed, world: true);
        float seconds = age * 0.001f;
        return Origin + Vector3.TransformNormal(local, Orientation) + world -
            Vector3.UnitZ * (0.5f * Gravity * seconds * seconds);
    }

    internal Vector3 Velocity(float age) =>
        SampleVelocity(Element, Body is null ? age / Life : 0, Seed, Orientation) * 1000f - Vector3.UnitZ * (Gravity * age * 0.001f);

    internal static Matrix4x4 ElementAxis(FxElemDef element, float age, uint seed,
        Matrix4x4 orientation)
    {
        if (element.SpawnAngles.Count < 3 || element.AngularVelocity.Count < 3)
            return orientation;
        Vector3 angles = new(
            SampleRange(element.SpawnAngles[0].Base, element.SpawnAngles[0].Amplitude, Random(seed, 12)) +
                age * SampleRange(element.AngularVelocity[0].Base, element.AngularVelocity[0].Amplitude, Random(seed, 3)),
            SampleRange(element.SpawnAngles[1].Base, element.SpawnAngles[1].Amplitude, Random(seed, 13)) +
                age * SampleRange(element.AngularVelocity[1].Base, element.AngularVelocity[1].Amplitude, Random(seed, 4)),
            SampleRange(element.SpawnAngles[2].Base, element.SpawnAngles[2].Amplitude, Random(seed, 14)) +
                age * SampleRange(element.AngularVelocity[2].Base, element.AngularVelocity[2].Amplitude, Random(seed, 5)));
        return Matrix4x4.CreateRotationX(angles.Z) *
            Matrix4x4.CreateRotationY(angles.X) * Matrix4x4.CreateRotationZ(angles.Y) * orientation;
    }

    private static Vector3 SampleDisplacement(FxElemDef element, float normalizedLife,
        float life, uint seed, bool world)
    {
        bool hasGraph = world ? element.Flags.HasWorldVelocityGraph : element.Flags.HasLocalVelocityGraph;
        if (!hasGraph || element.VelSamples.Count < 2) return Vector3.Zero;
        int segments = element.VelSamples.Count - 1;
        float progress = normalizedLife * segments;
        int full = Math.Min(segments - 1, (int)progress);
        Vector3 displacement = Vector3.Zero;
        for (int index = 0; index <= full; index++)
        {
            float end = index == full ? progress - index : 1;
            FxElemVelStateInFrame a = world ? element.VelSamples[index].World : element.VelSamples[index].Local;
            FxElemVelStateInFrame b = world ? element.VelSamples[index + 1].World : element.VelSamples[index + 1].Local;
            float weightB = end * end * 0.5f;
            float weightA = end - weightB;
            displacement += (SampleVector(a.Velocity, seed) * weightA +
                SampleVector(b.Velocity, seed) * weightB) * (life / segments);
        }
        return displacement;
    }

    private static Vector3 SampleVelocity(FxElemDef element, float normalizedLife, uint seed,
        Matrix4x4 orientation)
    {
        if (element.VelSamples.Count < 2) return Vector3.Zero;
        float progress = normalizedLife * (element.VelSamples.Count - 1);
        int index = Math.Min(element.VelSamples.Count - 2, (int)progress);
        float fraction = progress - index;
        Vector3 local = element.Flags.HasLocalVelocityGraph
            ? Vector3.Lerp(SampleVector(element.VelSamples[index].Local.Velocity, seed),
                SampleVector(element.VelSamples[index + 1].Local.Velocity, seed), fraction)
            : Vector3.Zero;
        Vector3 world = element.Flags.HasWorldVelocityGraph
            ? Vector3.Lerp(SampleVector(element.VelSamples[index].World.Velocity, seed),
                SampleVector(element.VelSamples[index + 1].World.Velocity, seed), fraction)
            : Vector3.Zero;
        return Vector3.TransformNormal(local, orientation) + world;
    }

    private static Vector3 SampleVector(FxElemVec3Range range, uint seed) => new(
        SampleRange(range.Base.X, range.Amplitude.X, Random(seed, 11)),
        SampleRange(range.Base.Y, range.Amplitude.Y, Random(seed, 12)),
        SampleRange(range.Base.Z, range.Amplitude.Z, Random(seed, 13)));
}
