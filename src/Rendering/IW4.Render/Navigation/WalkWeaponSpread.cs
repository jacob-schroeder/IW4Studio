using IW4.Game.Assets.Weapon;

namespace IW4.Render.Navigation;

// Normalized form of the 0..255 spread scale at playerState +0x2C4.
internal sealed class WalkWeaponSpread(WeaponDef definition)
{
    private readonly WeaponAdsViewAndSpreadFields _tuning = definition.AdsViewAndSpread;
    private float _scale;

    internal void Reset() => _scale = 0;

    internal void Advance(float seconds, MapWalkMovement walk, float yaw, float pitch, float aim)
    {
        if (seconds <= 0) return;
        // TU1.14 0x2C930-0x2CC78 adds turn and movement spread, otherwise applies decay.
        float decay = _tuning.HipSpreadDecayRate;
        if (decay == 0)
        {
            Reset();
            return;
        }
        if (!walk.Grounded)
            decay *= 0.5f;
        else if (walk.Stance == WalkStance.Crouched)
            decay *= _tuning.HipSpreadDuckedDecay;
        else if (walk.Stance == WalkStance.Prone)
            decay *= _tuning.HipSpreadProneDecay;

        float added = 0;
        if (aim < 1)
        {
            float degrees = (MathF.Abs(yaw) + MathF.Abs(pitch)) * (180 / MathF.PI);
            added = degrees * 0.01f * _tuning.HipSpreadTurnAdd;
            float speed = walk.GroundVelocity.Length();
            if (speed > 1)
                added += seconds * _tuning.HipSpreadMoveAdd * speed / MapWalkMovement.StandingSpeed;
            if (!walk.Grounded) added += seconds * 2.56f;
        }
        float scale = _scale + (added > 0 ? added : -seconds * decay);
        _scale = float.IsFinite(scale) ? Math.Clamp(scale, 0, 1) : 0;
    }

    internal float Fire(float height, float aim)
    {
        // 0x335D8 interpolates the stance limits during a height transition.
        float minimum, maximum;
        if (height > WalkViewHeight.Crouched)
        {
            float t = (height - WalkViewHeight.Crouched) / (WalkViewHeight.Standing - WalkViewHeight.Crouched);
            minimum = float.Lerp(_tuning.HipSpreadDuckedMin, _tuning.HipSpreadStandMin, t);
            maximum = float.Lerp(_tuning.HipSpreadDuckedMax, _tuning.HipSpreadStandMax, t);
        }
        else
        {
            float t = (height - WalkViewHeight.Prone) / (WalkViewHeight.Crouched - WalkViewHeight.Prone);
            minimum = float.Lerp(_tuning.HipSpreadProneMin, _tuning.HipSpreadDuckedMin, t);
            maximum = float.Lerp(_tuning.HipSpreadProneMax, _tuning.HipSpreadDuckedMax, t);
        }

        // 0x1C144C substitutes the ADS minimum only at full aim. 0x2DC40
        // applies the fire increment for subsequent hip shots.
        if (aim >= 1) minimum = definition.Projectile.GunKickAndDistance.AdsSpread;
        float degrees = float.Lerp(minimum, maximum, _scale);
        if (aim < 1 && float.IsFinite(_tuning.HipSpreadFireAdd))
            _scale = Math.Clamp(_scale + _tuning.HipSpreadFireAdd, 0, 1);
        return degrees is > 0 and < 90 ? MathF.Tan(degrees * (MathF.PI / 180)) : 0;
    }
}
