using System.Numerics;
using IW4.Game.Assets.Weapon;
using Slot = IW4.Game.Assets.Weapon.WeaponAnimationSlot;

namespace IW4.Render.Navigation;

// One selected primary weapon, with a simulated magazine and unlimited reserve for preview.
internal sealed class WalkWeapon
{
    private readonly WeaponDef _definition;
    private readonly WalkWeaponMotion _motion;
    private readonly WalkWeaponSpread _spread;
    private readonly int _capacity;
    private readonly double _interval;
    private Slot _action;
    private double _elapsed;
    private double _idleMilliseconds;
    private double _duration;
    private double _cooldown;
    private int _rounds;
    private int _burst;
    private bool _held;
    private bool _pendingShot;
    private bool _pendingReload;
    private bool _roundsAdded;

    internal WalkWeapon(XModelRenderLod lod, IReadOnlySet<int> hiddenBones, WalkWeaponPose pose,
        WeaponVariantDef variant, WeaponDef definition, WalkWeaponSounds sounds, WalkWeaponEffects effects)
    {
        Lod = lod;
        HiddenBones = hiddenBones;
        Pose = pose;
        Sounds = sounds;
        Effects = effects;
        Aim = new WalkWeaponAim(variant, definition);
        _motion = new WalkWeaponMotion(definition);
        _spread = new WalkWeaponSpread(definition);
        _definition = definition;
        _interval = variant.FireTime > 0 ? variant.FireTime / 1000d : pose.Duration(Slot.Fire, definition.Timing);
        CanReload = pose.Has(Slot.Reload) || pose.Has(Slot.ReloadEmpty);
        CanAim = definition.TailFlags.AimDownSight != 0 && (pose.Has(Slot.AdsUp) || pose.Has(Slot.AdsDown));
        _capacity = CanReload ? Math.Max(0, variant.ClipSize) : 0;
        float scale = definition.AimMovementTuning.SprintDurationScale;
        SprintDurationScale = float.IsFinite(scale) && scale > 0 ? scale : 1;
        Reset();
    }

    internal XModelRenderLod Lod { get; }
    internal IReadOnlySet<int> HiddenBones { get; }
    internal WalkWeaponPose Pose { get; }
    internal WalkWeaponSounds Sounds { get; }
    internal WalkWeaponEffects Effects { get; }
    internal Matrix4x4 ViewPlacement { get; private set; }
    internal WalkWeaponAim Aim { get; }
    internal bool CanReload { get; }
    internal bool CanAim { get; }
    internal float SprintDurationScale { get; }

    private bool Reloading => _action is Slot.Reload or Slot.ReloadEmpty or Slot.ReloadStart or Slot.ReloadEnd;
    private bool Sprinting => _action is Slot.SprintIn or Slot.SprintLoop or Slot.SprintOut;
    private bool Empty => _capacity > 0 && _rounds == 0;

    internal void Reset()
    {
        _rounds = _capacity;
        _burst = 0;
        _cooldown = 0;
        _idleMilliseconds = 0;
        _held = _pendingShot = _pendingReload = false;
        Aim.Reset();
        _motion.Reset();
        _spread.Reset();
        Sounds.Reset();
        Effects.Reset();
        Start(Slot.Idle);
        SamplePose(0);
    }

    internal bool CanSprint(bool fire, bool aim, bool reload) =>
        !fire && !(aim && CanAim) && !(reload && CanReload) && !Reloading && !Empty &&
        !_pendingShot && !_pendingReload && _burst == 0 && _cooldown <= 0 && Aim.Fraction == 0;

    internal void Advance(double seconds, bool fire, bool aim, bool reload, MapWalkMovement walk,
        float yawDeltaRadians, float pitchDeltaRadians)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return;
        double previous = _elapsed;
        _elapsed += seconds;
        Sounds.Advance(_action, previous, _elapsed, _duration);
        _cooldown -= seconds;
        bool pressed = fire && !_held;
        if (Empty && pressed && !Reloading) Sounds.DryFire();
        _held = fire;
        if (!Reloading)
        {
            _pendingReload |= reload && CanReload;
            _pendingShot |= pressed && (_cooldown <= 0 || Sprinting);
        }

        float elapsed = MapRenderCameraUpdateTiming.ClampElapsedSeconds(seconds);
        _spread.Advance(elapsed, walk, yawDeltaRadians, pitchDeltaRadians, Aim.Fraction);
        FinishAction();
        UpdateSprint(walk.Sprinting);
        if (!Sprinting && !Reloading)
            UpdateTrigger(fire, pressed, walk);

        bool raise = aim && CanAim && !Sprinting && (!Empty || _definition.TailFlags.NoAdsWhenMagEmpty == 0);
        if (Reloading)
            raise &= CanReturnToAim();
        float previousAim = Aim.Fraction;
        Aim.Advance(raise, (float)seconds);
        Sounds.Aim(previousAim, Aim.Fraction);
        bool continuing = _burst > 0 || fire && _definition.FireType == WeaponFireType.FullAuto;
        if ((!continuing || Empty || Reloading) && _cooldown <= 0)
            Sounds.StopFire();
        _motion.Advance(elapsed, walk, yawDeltaRadians, pitchDeltaRadians, Aim.Fraction);
        SamplePose(seconds);
    }

    private void SamplePose(double seconds)
    {
        float progress = _duration > 0 ? (float)Math.Clamp(_elapsed / _duration, 0, 1) : 0;
        Pose.Sample(_action, progress, Aim.Fraction, Aim.UpWeight);
        // Rotate the whole assembly about tag_view, independently of the action clip.
        ViewPlacement = Matrix4x4.CreateTranslation(-Pose.ViewOrigin) * _motion.Placement(AdvanceIdle(seconds));
    }

    private Vector3 AdvanceIdle(double seconds)
    {
        // TU1.14 0x35738 checks the weapon flag even if the preview lacks its ADS clips.
        var tuning = _definition.AdsViewAndSpread;
        float amount = tuning.HipIdleAmount;
        float speed = tuning.HipIdleSpeed;
        if (_definition.TailFlags.AimDownSight != 0)
        {
            amount = float.Lerp(amount, tuning.AdsIdleAmount, Aim.Fraction);
            speed = float.Lerp(speed, tuning.AdsIdleSpeed, Aim.Fraction);
        }
        else if (amount == 0)
        {
            amount = 80;
            speed = 1;
        }
        if (!float.IsFinite(amount) || !float.IsFinite(speed)) return Vector3.Zero;

        // 0x35948 advances a scaled millisecond clock. Retain sub-ms time across desktop frames.
        _idleMilliseconds += seconds * 1000 * speed;
        if (_definition.Overlay.Reticle != WeaponOverlayReticle.None)
            amount *= 1 - Aim.Fraction;
        if (amount == 0) return Vector3.Zero;

        // 0x36BF0-0x36C70 adds roll, yaw and pitch in hundredths of a degree.
        float time = (float)Math.Truncate(_idleMilliseconds);
        float amplitude = amount * 0.01f;
        float roll = MathF.Sin(time * 0.0005f) * amplitude;
        float yaw = MathF.Sin(time * 0.0007f) * amplitude;
        float pitch = MathF.Sin(time * 0.001f) * amplitude;
        return new Vector3(pitch, yaw, roll);
    }

    private void Start(Slot slot, double elapsed = 0)
    {
        _action = slot;
        _duration = Pose.Duration(slot, _definition.Timing);
        _elapsed = elapsed;
        _roundsAdded = false;
        Sounds.Start(slot, Empty);
        Sounds.Advance(slot, -1, elapsed, _duration);
    }

    private void FinishAction()
    {
        if (Reloading) UpdateMagazine();
        if (_elapsed < _duration) return;
        double excess = _elapsed - _duration;
        switch (_action)
        {
            case Slot.Idle:
            case Slot.EmptyIdle:
            case Slot.SprintLoop:
                if (_duration > 0)
                {
                    _elapsed %= _duration;
                    Sounds.Advance(_action, -1, _elapsed, _duration);
                }
                return;
            case Slot.SprintIn:
                Start(Slot.SprintLoop, excess);
                return;
            case Slot.ReloadStart:
            case Slot.Reload:
            case Slot.ReloadEmpty:
                if (_definition.TailFlags.SegmentedReload != 0)
                {
                    if (_rounds < _capacity && (!_held || Empty))
                    {
                        Start(ReloadSlot(), excess);
                        return;
                    }
                    if (Pose.Has(Slot.ReloadEnd))
                    {
                        Start(Slot.ReloadEnd, excess);
                        return;
                    }
                }
                break;
        }
        Start(Empty && Pose.Has(Slot.EmptyIdle) ? Slot.EmptyIdle : Slot.Idle, excess);
        if (Empty) _pendingReload = true;
    }

    private void UpdateSprint(bool sprinting)
    {
        if (!Pose.Has(Slot.SprintLoop)) return;
        if (sprinting && _action is not (Slot.SprintIn or Slot.SprintLoop))
        {
            if (Pose.Has(Slot.SprintIn))
                ChangeSprintDirection(Slot.SprintIn, _action == Slot.SprintOut);
            else
                Start(Slot.SprintLoop);
        }
        else if (!sprinting && _action is Slot.SprintIn or Slot.SprintLoop)
        {
            if (Pose.Has(Slot.SprintOut))
                ChangeSprintDirection(Slot.SprintOut, _action == Slot.SprintIn);
            else
                Start(Slot.Idle);
        }
    }

    private void ChangeSprintDirection(Slot slot, bool reversing)
    {
        // Preserve normalized progress when a quick tap reverses an unfinished transition.
        double fraction = reversing ? 1 - Math.Min(1, _elapsed / _duration) : 0;
        Start(slot);
        _elapsed = fraction * _duration;
    }

    private void UpdateTrigger(bool fire, bool pressed, MapWalkMovement walk)
    {
        if (_cooldown > 0) return;
        if (_pendingReload)
        {
            _pendingShot = _pendingReload = false;
            _burst = 0;
            Start(_definition.TailFlags.SegmentedReload != 0 && Pose.Has(Slot.ReloadStart)
                ? Slot.ReloadStart : ReloadSlot());
            return;
        }

        bool repeating = _burst > 0 || (fire && !pressed && _definition.FireType == WeaponFireType.FullAuto);
        if (Empty || (!_pendingShot && !repeating)) return;
        _pendingShot = false;
        if (_burst > 0)
            _burst--;
        else
            _burst = _definition.FireType switch
            {
                WeaponFireType.BurstFire2 => 1,
                WeaponFireType.BurstFire3 => 2,
                WeaponFireType.BurstFire4 => 3,
                _ => 0
            };

        if (_rounds > 0) _rounds--;
        if (Empty) _burst = 0;
        // TU1.14 0x30150 gates shots by FireTime, independent of clip length.
        double excess = repeating && _cooldown > -_interval ? -_cooldown : 0;
        _cooldown = _interval - excess;
        Start(FireSlot(), excess);
        Effects.Fire(_spread.Fire(walk.ViewHeight, Aim.Fraction));
    }

    private Slot FireSlot()
    {
        if (Aim.Fraction >= 1)
        {
            if (Empty && Pose.Has(Slot.AdsLastShot)) return Slot.AdsLastShot;
            if (Pose.Has(Slot.AdsFire)) return Slot.AdsFire;
        }
        return Empty && Pose.Has(Slot.LastShot) ? Slot.LastShot : Slot.Fire;
    }

    private Slot ReloadSlot() =>
        !Pose.Has(Slot.Reload) || (Empty && Pose.Has(Slot.ReloadEmpty)) ? Slot.ReloadEmpty : Slot.Reload;

    private void UpdateMagazine()
    {
        if (_roundsAdded || _action == Slot.ReloadEnd) return;
        bool start = _action == Slot.ReloadStart;
        var timing = _definition.Timing;
        int addTime = start ? timing.ReloadStartAddTime : timing.ReloadAddTime;
        double addAt = addTime > 0 ? Math.Min(_duration, addTime / 1000d) : _duration;
        if (_elapsed < addAt) return;
        _roundsAdded = true;
        if (_definition.TailFlags.SegmentedReload == 0)
        {
            _rounds = _capacity;
            return;
        }
        int count = start ? Math.Max(0, _definition.Physics.ReloadStartAdd) : Math.Max(1, _definition.Physics.ReloadAmmoAdd);
        _rounds += Math.Min(count, _capacity - _rounds);
    }

    private bool CanReturnToAim()
    {
        if (_definition.TailFlags.SegmentedReload != 0 && _action != Slot.ReloadEnd)
            return false;
        return _duration - _elapsed <= _definition.Accuracy.PositionReloadTransitionTime / 1000d;
    }
}
