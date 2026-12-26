using IW4.Game.Assets.Weapon;

namespace IW4.Render.Navigation;

internal sealed class WalkWeaponAim(WeaponVariantDef variant, WeaponDef definition)
{
    private bool _raising;
    private float _startFraction;
    private float _startZoom;
    private float _zoom;

    internal float Fraction { get; private set; }
    internal float UpWeight { get; private set; }

    internal void Reset()
    {
        _raising = false;
        Fraction = UpWeight = _zoom = _startZoom = _startFraction = 0;
    }

    internal void Advance(bool raise, float seconds)
    {
        if (_raising != raise)
        {
            _raising = raise;
            _startFraction = Fraction;
            _startZoom = _zoom;
        }

        // 0x2CC80 advances the sight fraction using the definition's per-ms rates.
        float rate = raise ? definition.AdsTransitionInRate : definition.AdsTransitionOutRate;
        if (!float.IsFinite(rate) || rate <= 0)
        {
            int time = raise ? variant.AdsTransitionInTime : variant.AdsTransitionOutTime;
            rate = 1f / Math.Max(1, time);
        }
        float direction = raise ? 1 : -1;
        Fraction = Math.Clamp(Fraction + direction * seconds * 1000 * rate, 0, 1);
        // 0x8B890 passes the 0.1 second goal time at 0x720CB0 to XAnim.
        UpWeight = Math.Clamp(UpWeight + direction * seconds / 0.1f, 0, 1);

        float target = raise ? 1 : 0;
        if (Fraction == target)
        {
            _zoom = target;
            return;
        }

        // 0x8E7B0 uses separate zoom windows. Rebase a partial reversal at
        // the current zoom so switching curves cannot jump the camera.
        var tuning = definition.AimMovementTuning;
        float window = raise ? tuning.AdsZoomInFraction : tuning.AdsZoomOutFraction;
        float start = ZoomCurve(_startFraction, window);
        float progress = start == target
            ? (Fraction - _startFraction) / (target - _startFraction)
            : (ZoomCurve(Fraction, window) - start) / (target - start);
        _zoom = float.Lerp(_startZoom, target, Math.Clamp(progress, 0, 1));
    }

    private static float ZoomCurve(float fraction, float window)
    {
        if (fraction is 0 or 1) return fraction;
        if (!float.IsFinite(window) || window <= 0) return 0;
        return Math.Clamp(1 - (1 - fraction) / window, 0, 1);
    }

    internal float FieldOfView(float verticalFov)
    {
        float zoomFov = variant.AdsZoomFov;
        if (_zoom == 0 || !float.IsFinite(zoomFov) || zoomFov <= 0)
            return verticalFov;

        // 0x80418 interpolates angles. 0x2585C8 multiplies the horizontal
        // half-angle tangent by 0.75 to get the vertical projection.
        float horizontal = 2 * MathF.Atan(MathF.Tan(verticalFov / 2) * (4f / 3));
        float aimed = zoomFov * MathF.PI / 180;
        if (aimed >= horizontal) return verticalFov;
        return 2 * MathF.Atan(MathF.Tan(float.Lerp(horizontal, aimed, _zoom) / 2) * 0.75f);
    }
}
