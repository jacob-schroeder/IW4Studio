using IW4.Game.Assets.Sound;

namespace IW4.Desktop.Audio;

internal sealed record SoundEmitterPlayback(bool Looping, float Volume, float Pitch,
    float DistanceMin, float DistanceMax, byte Channel, bool EnforcesDistanceGate, SndCurve? Curve)
{
    internal float Gain(float distance)
    {
        if (!float.IsFinite(distance) || distance >= DistanceMax || (EnforcesDistanceGate && distance < DistanceMin)) return 0;
        if (distance <= DistanceMin) return Volume;
        float fraction = (distance - DistanceMin) / (DistanceMax - DistanceMin);
        if (Curve is not null && Curve.KnotCount >= 2 && Curve.Knots.Count >= Curve.KnotCount)
            for (int index = 1; index < Curve.KnotCount; index++)
            {
                SndCurveKnot left = Curve.Knots[index - 1], right = Curve.Knots[index];
                if (fraction > right.X) continue;
                if (!float.IsFinite(left.X) || !float.IsFinite(right.X) || !float.IsFinite(left.Y) ||
                    !float.IsFinite(right.Y) || right.X <= left.X) break;
                float point = Math.Clamp((fraction - left.X) / (right.X - left.X), 0, 1);
                return Volume * Math.Clamp(left.Y + (right.Y - left.Y) * point, 0, 1);
            }
        return Volume * (1 - fraction);
    }
}
