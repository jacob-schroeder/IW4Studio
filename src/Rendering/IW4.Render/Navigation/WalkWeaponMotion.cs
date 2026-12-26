using System.Numerics;
using IW4.Game.Assets.Weapon;
using IW4.Game.Math;
using IW4.Render.Transforms;

namespace IW4.Render.Navigation;

// TU1.14 0x36318 composes weapon angles in pitch/yaw/roll degrees, separately
// from the forward/left/up origin. Neither changes the player's camera.
internal sealed class WalkWeaponMotion(WeaponDef definition)
{
    // Multiplayer dvars registered at 0x1DC4C-0x1DD8C.
    private const float BobAmplitudeBase = 0.16f;
    private const float BobMaximum = 8;
    private const float BobLag = 0.25f;
    private const float BobRollScale = 1.5f;
    private const float DegreesPerRadian = 180 / MathF.PI;
    private const float RadiansPerDegree = MathF.PI / 180;
    private float _idleFactor = 1;
    private float _movementWeight;
    private Vector3 _movementOrigin;
    private Vector3 _movementAngles;
    private Vector3 _bobAngles;
    private Vector2 _swayAngles;
    private Vector2 _swayOrigin;

    internal void Reset()
    {
        _idleFactor = 1;
        _movementWeight = 0;
        _movementOrigin = _movementAngles = _bobAngles = Vector3.Zero;
        _swayAngles = _swayOrigin = Vector2.Zero;
    }

    internal void Advance(float seconds, MapWalkMovement walk, float yawDeltaRadians,
        float pitchDeltaRadians, float aim)
    {
        float speed = walk.GroundVelocity.Length();
        if (seconds <= 0 || !float.IsFinite(speed) ||
            !float.IsFinite(yawDeltaRadians) || !float.IsFinite(pitchDeltaRadians))
            return;

        AdvanceMovement(seconds, speed, walk.GroundVelocity.Y, aim, walk.Stance);
        AdvanceBob(walk, speed, aim);
        AdvanceSway(seconds, yawDeltaRadians, pitchDeltaRadians, aim);
    }

    internal Matrix4x4 Placement(Vector3 idleAngles)
    {
        Vector3 angles = idleAngles * _idleFactor + _bobAngles + _movementAngles * _movementWeight -
            new Vector3(_swayAngles, 0);
        Vector3 offset = _movementOrigin * _movementWeight +
            new Vector3(0, -_swayOrigin.X, _swayOrigin.Y);
        // 0x36D3C rotates the origin offset by the bob axes alone.
        if (offset != Vector3.Zero) offset = Vector3.TransformNormal(offset, Rotation(_bobAngles));
        return Rotation(angles) * Matrix4x4.CreateTranslation(offset);
    }

    private void AdvanceMovement(float seconds, float speed, float rightSpeed, float aim, WalkStance stance)
    {
        // 0x36E58-0x36FD4 combines the stance pose and signed strafe along view right.
        var rates = definition.PositionalMovement;
        var movement = definition.ViewMovement;
        var idle = definition.AdsViewAndSpread;
        var (offset, move, rotation, minimum, idleFactor) = stance switch
        {
            WalkStance.Prone => (movement.ProneOffset, movement.ProneMove, movement.ProneRotation,
                rates.ProneMoveMinSpeed, idle.IdleProneFactor),
            WalkStance.Crouched => (movement.DuckedOffset, movement.DuckedMove, movement.DuckedRotation,
                rates.DuckedMoveMinSpeed, idle.IdleCrouchFactor),
            _ => (default(Vec3), movement.StandMove, movement.StandRotation, rates.StandMoveMinSpeed, 1f)
        };
        Vector3 origin = Vector(offset), angles = Vector3.Zero;
        if (speed > 0 && speed > minimum && minimum >= 0 && minimum < MapWalkMovement.StandingSpeed)
        {
            float amount = MathF.Min(1, (speed - minimum) / (MapWalkMovement.StandingSpeed - minimum));
            float strafe = rightSpeed / speed;
            origin += (Vector(move) + Vector(movement.StrafeMove) * strafe) * amount;
            angles = (Vector(rotation) + Vector(movement.StrafeRotation) * strafe) *
                (amount * (1 - aim));
        }
        bool prone = stance == WalkStance.Prone;
        float moveRate = prone ? rates.PositionProneMoveRate : rates.PositionMoveRate;
        float rotationRate = prone ? rates.PositionProneRotationRate : rates.PositionRotationRate;
        _movementOrigin = Vector3.Lerp(_movementOrigin, origin, Blend(moveRate, seconds));
        _movementAngles = Vector3.Lerp(_movementAngles, angles, Blend(rotationRate, seconds));
        _movementWeight = MathF.Max(0, 1 - 2 * aim);
        // 0x36B64 eases idle amplitude by 0.5 per second as stance changes.
        if (float.IsFinite(idleFactor))
            _idleFactor += Math.Clamp(idleFactor - _idleFactor, -0.5f * seconds, 0.5f * seconds);
    }

    private void AdvanceBob(MapWalkMovement walk, float speed, float aim)
    {
        float phase = walk.BobCycle * (MathF.Tau / 255) + BobLag * MathF.PI;
        float amplitude = speed * BobAmplitudeBase;
        var (horizontalScale, verticalScale) = walk.Stance switch
        {
            WalkStance.Prone => (0.02f, 0.005f),
            WalkStance.Crouched => (0.045f * (1 - aim), 0.025f * (1 - aim)),
            _ when walk.Sprinting => (0.02f, 0.014f),
            _ => (0.055f * (1 - aim), 0.025f * (1 - aim))
        };
        float horizontal = amplitude * horizontalScale;
        float vertical = amplitude * verticalScale;

        // 0x368B0-0x36958 and 0x36198. Roll uses a delayed, one-sided horizontal wave.
        float pitch = -0.75f * MathF.Min(vertical, BobMaximum) *
            (MathF.Sin(2 * phase) + 0.2f * MathF.Cos(4 * phase));
        float yaw = -MathF.Min(horizontal, BobMaximum) * MathF.Sin(phase);
        float roll = MathF.Min(horizontal * BobRollScale, BobMaximum) *
            MathF.Min(0, MathF.Sin(phase - 0.47123894f));
        float factor = definition.AdsViewAndSpread.AdsBobFactor;
        float scale = float.IsFinite(factor) ? float.Lerp(1, factor, aim) : 1;
        if (definition.Overlay.Reticle != WeaponOverlayReticle.None) scale *= 1 - aim;
        _bobAngles = new Vector3(pitch, yaw, roll) * scale;
    }

    private void AdvanceSway(float seconds, float yawDeltaRadians, float pitchDeltaRadians, float aim)
    {
        // 0x371C8 normalizes the measured turn to a 60 Hz frame before clamping.
        var tuning = definition.AdsViewAndSpread;
        float maximum = float.Lerp(tuning.SwayMaxAngle, tuning.AdsSwayMaxAngle, aim);
        float rate = float.Lerp(tuning.SwayLerpSpeed, tuning.AdsSwayLerpSpeed, aim);
        if (!float.IsFinite(maximum) || maximum <= 0 || !float.IsFinite(rate) || rate <= 0 ||
            (aim > 0 && definition.Overlay.Reticle != WeaponOverlayReticle.None))
        {
            _swayAngles = _swayOrigin = Vector2.Zero;
            return;
        }

        float pitch = Math.Clamp(pitchDeltaRadians * DegreesPerRadian / (60 * seconds), -maximum, maximum);
        float yaw = Math.Clamp(yawDeltaRadians * DegreesPerRadian / (60 * seconds), -maximum, maximum);
        var angles = new Vector2(pitch * Scale(tuning.SwayPitchScale, tuning.AdsSwayPitchScale),
            yaw * Scale(tuning.SwayYawScale, tuning.AdsSwayYawScale));
        var origin = new Vector2(yaw * Scale(tuning.SwayHorizontalScale, tuning.AdsSwayHorizontalScale),
            pitch * Scale(tuning.SwayVerticalScale, tuning.AdsSwayVerticalScale));
        float blend = Blend(rate, seconds);
        _swayAngles = Vector2.Lerp(_swayAngles, angles, blend);
        _swayOrigin = Vector2.Lerp(_swayOrigin, origin, blend);

        float Scale(float hip, float ads)
        {
            float value = float.Lerp(hip, ads, aim);
            return float.IsFinite(value) ? value : 0;
        }
    }

    private static float Blend(float rate, float seconds) =>
        float.IsFinite(rate) ? Math.Clamp(rate * seconds, 0, 1) : 0;

    private static Vector3 Vector(Vec3 value)
    {
        var vector = new Vector3(value.X, value.Y, value.Z);
        return RenderNumerics.IsFinite(vector) ? vector : Vector3.Zero;
    }

    private static Matrix4x4 Rotation(Vector3 angles) =>
        Matrix4x4.CreateRotationX(angles.Z * RadiansPerDegree) *
        Matrix4x4.CreateRotationY(angles.X * RadiansPerDegree) *
        Matrix4x4.CreateRotationZ(angles.Y * RadiansPerDegree);
}
