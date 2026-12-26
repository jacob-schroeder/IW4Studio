using System.Numerics;
using IW4.Game.Assets.Fx;
using IW4.Render.Collision;
using static IW4.Render.EditorPreview.FxPreviewRandom;

namespace IW4.Render.EditorPreview;

// Keep only complete native steps. A partial step is resampled from its
// boundary so pausing, changing the frame rate and seeking agree.
internal sealed class FxParticlePath
{
    private const int StepMilliseconds = 50;
    private FxMotionState _checkpoint;
    private int _eventCount;
    private readonly List<FxSpawnEvent> _events = [];

    internal IReadOnlyList<FxSpawnEvent> Events => _events;

    internal FxMotionState Sample(in FxParticleMotion motion, float age, MapCollisionWorld? world, bool emit)
    {
        if (_checkpoint.Age == 0 || age < _checkpoint.Age)
        {
            _checkpoint = new FxMotionState(motion.Origin);
            _eventCount = 0;
        }
        if (_events.Count > _eventCount)
            _events.RemoveRange(_eventCount, _events.Count - _eventCount);

        // default_mp.elf 0x161048 divides long sweeps at 50 ms boundaries.
        while (!_checkpoint.Dead && !_checkpoint.Resting && age - _checkpoint.Age >= StepMilliseconds)
        {
            float end = NextAge(_checkpoint.Age, StepMilliseconds, age);
            Advance(motion, ref _checkpoint, end, world, emit);
            _eventCount = _events.Count;
        }
        var state = _checkpoint;
        if (!state.Dead && !state.Resting && age > state.Age)
            Advance(motion, ref state, age, world, emit);
        return state;
    }

    // Long-running loops can outlive the single-precision millisecond range.
    private static float NextAge(float age, float step, float end) =>
        Math.Min(end, Math.Max(MathF.BitIncrement(age), age + step));

    private void Advance(in FxParticleMotion motion, ref FxMotionState state, float end,
        MapCollisionWorld? world, bool emit)
    {
        FxElemDef element = motion.Element;
        var bounds = element.CollBounds;
        var offset = new Vector3(bounds.MidPoint.X, bounds.MidPoint.Y, bounds.MidPoint.Z);
        var halfSize = new Vector3(bounds.HalfSize.X, bounds.HalfSize.Y, bounds.HalfSize.Z);
        if (motion.Body is { } body)
        {
            Matrix4x4 axis = FxParticleMotion.ElementAxis(element, state.Age, motion.Seed, motion.Orientation);
            offset = Vector3.TransformNormal(body.Center, axis);
            halfSize = body.HalfSize(axis);
        }
        Vector3 start = state.Position;
        float begin = state.Age;
        while (state.Age < end)
        {
            float duration = end - state.Age;
            Vector3 next = motion.Position(end) - motion.Position(state.Age) + state.Position +
                state.VelocityOffset * (duration * 0.001f);
            if (world is null || (!element.Flags.UsesCollision && motion.Body is null) ||
                !world.TraceEffect(state.Position + offset, next + offset, halfSize, out var hit, element.UseItemClip != 0) ||
                hit.StartSolid)
            {
                state.Position = next;
                state.Age = end;
                break;
            }

            // 0x160B10 uses the unrounded fraction for position and whole
            // milliseconds for the contact clock. The child faces the plane normal.
            state.Position = Vector3.Lerp(state.Position, next, hit.Fraction);
            float delta = MathF.Floor(duration * hit.Fraction);
            float contact = state.Age + delta;
            Vector3 incoming = motion.Velocity(contact) + state.VelocityOffset;
            if (element.EffectOnImpact.Name is not null && (element.Flags.DiesOnTouch || incoming.LengthSquared() > 1))
                _events.Add(new FxSpawnEvent(contact, state.Position, hit.Normal, true));
            if (element.Flags.DiesOnTouch)
            {
                state.Age = contact;
                state.Dead = true;
                break;
            }

            float reflection = SampleRange(element.ReflectionFactor.Base, element.ReflectionFactor.Amplitude,
                Random(motion.Seed, 16));
            Vector3 outgoing = motion.Body?.Reflect(incoming, hit.Normal) ??
                Vector3.Reflect(incoming, hit.Normal) * reflection;
            state.Age = NextAge(state.Age, Math.Max(1, delta), end);
            if (delta == 0 && outgoing.LengthSquared() <= 1 && hit.Normal.Z > 0.7f)
            {
                state.Resting = true;
                break;
            }
            state.VelocityOffset += outgoing - incoming;
        }
        if (emit) EmitAlongPath(motion, ref state, start, begin);
    }

    private void EmitAlongPath(in FxParticleMotion motion, ref FxMotionState state, Vector3 start, float begin)
    {
        // 0x1618AC..0x161A88 carries the unused distance in one byte and
        // interpolates the child's position and birth time along the step.
        Vector3 travel = state.Position - start;
        float length = travel.Length();
        if (length <= 0) return;
        FxElemDef element = motion.Element;
        float spacing = SampleRange(element.EmitDist.Base, element.EmitDist.Amplitude, Random(motion.Seed, 20)) +
            element.EmitDistVariance.Base;
        float variance = element.EmitDistVariance.Amplitude;
        float maximum = spacing + variance;
        if (maximum <= 0) return;
        float distance = -maximum * (state.EmissionFraction / 256f);
        Vector3 direction = element.Flags.EmitOrientedByElement ? Vector3.TransformNormal(Vector3.UnitX, motion.Orientation) : travel / length;
        for (int i = 0; i < FxSpritePreview.MaximumSequencesPerElement; i++)
        {
            float step = spacing + variance * Random(motion.Seed, state.EmissionSequence + 21);
            if (step <= 0 || distance + step > length) break;
            distance = Math.Max(0, distance + step);
            float fraction = distance / length;
            _events.Add(new FxSpawnEvent(begin + MathF.Floor((state.Age - begin) * fraction),
                start + travel * fraction, direction, false));
            state.EmissionSequence++;
        }
        state.EmissionFraction = (byte)Math.Clamp((int)((length - distance) * 256 / maximum + 0.5f), 0, 255);
    }
}
