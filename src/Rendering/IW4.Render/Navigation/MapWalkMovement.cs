using System.Numerics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Material;
using IW4.Render.Collision;
using IW4.Render.Transforms;

namespace IW4.Render.Navigation;

// Per-viewport player movement. Only the compiled collision index is shared.
internal sealed class MapWalkMovement
{
    internal const float EyeHeight = WalkViewHeight.Standing;
    internal const float StandingSpeed = 190;
    private const float StandingHeight = 70;
    private const float NearPlane = 4;
    private const float Gravity = 800;
    private const float JumpHeight = 39;
    private const float StopSpeed = 100;
    private const float Friction = 5.5f;
    private const float SprintTime = 4;
    private const float MaxSprintTime = 16.383f;
    private const float SprintScale = 1.5f;
    private const float SpawnDrop = 256;
    private const float MaximumStepSeconds = 1f / 120;
    private readonly MapCollisionWorld _world;
    private readonly Vector3 _spawn;
    private readonly MapCollisionHit _spawnGround;
    private readonly WalkViewHeight _view = new();
    private WalkMotion _motion;
    private MapCollisionHit _ground;
    private float _jumpCooldown;
    private float _sprintRemaining;
    private bool _sprintButtonUpRequired;
    private bool _sprinting;
    private float _stepOffset;

    private MapWalkMovement(MapCollisionWorld world, Vector3 spawn, MapCollisionHit ground)
    {
        _world = world;
        _spawn = spawn;
        _spawnGround = ground;
        Reset();
    }

    internal event Action<MaterialSurfaceType, FootstepKind>? Footstep;
    internal Vector3 Eye => _motion.Feet + Vector3.UnitZ * (_view.Height + _stepOffset);
    internal WalkStance Stance { get; private set; }
    internal bool Sprinting => _sprinting;
    internal Vector2 GroundVelocity { get; private set; }
    internal float BobCycle { get; private set; }
    internal float ViewHeight => _view.Height;
    internal bool Grounded => _ground.Normal != Vector3.Zero;

    // 0x21988 selects the movement scale from the target view height.
    private float SpeedScale => Stance switch
    {
        WalkStance.Prone => 0.15f,
        WalkStance.Crouched => 0.65f,
        _ => _sprinting ? SprintScale : 1
    };

    private static float HullHeight(WalkStance stance) => stance switch
    {
        WalkStance.Prone => 30,
        WalkStance.Crouched => 50,
        _ => StandingHeight
    };

    internal static MapWalkMovement? TrySpawn(MapCollisionWorld world, Vector3 feet)
    {
        if (!RenderNumerics.IsFinite(feet))
            return null;

        // A flying camera can be lower than a standing eye. Allow one stair of
        // clearance, but never put the player through a floor to find a spawn.
        if (!WalkMotion.TryLand(world, feet, SpawnDrop, StandingHeight, out Vector3 landing, out var ground) &&
            !WalkMotion.TryLand(world, feet + Vector3.UnitZ * WalkMotion.StepHeight, SpawnDrop,
                StandingHeight, out landing, out ground))
            return null;

        return world.TracePlayer(landing, landing, StandingHeight).StartSolid
            ? null
            : new MapWalkMovement(world, landing, ground);
    }

    internal void Reset()
    {
        _motion = new WalkMotion(_spawn, Vector3.Zero);
        _ground = _spawnGround;
        Stance = WalkStance.Standing;
        _view.Reset();
        GroundVelocity = Vector2.Zero;
        BobCycle = 0;
        _jumpCooldown = 0;
        _sprintRemaining = MaxSprintTime;
        _sprintButtonUpRequired = false;
        _sprinting = false;
        _stepOffset = 0;
    }

    internal void ChangeStance(WalkStance stance)
    {
        if (stance == Stance || !Grounded) return;
        // Test the expanded hull at the feet before allowing the eye to rise.
        float height = HullHeight(stance);
        if (height > HullHeight(Stance) && _world.TracePlayer(_motion.Feet, _motion.Feet, height).StartSolid)
            return;

        Stance = stance;
        if (_sprinting) _sprintButtonUpRequired = true;
        _sprinting = false;
    }

    internal void Advance(Vector3 forward, Vector2 input, bool sprint, bool canSprint, bool jump, float elapsed,
        float sprintDurationScale, bool aiming)
    {
        if (elapsed <= 0) return;
        if (jump && Stance != WalkStance.Standing)
        {
            ChangeStance(WalkStance.Standing);
            jump = false;
        }

        // Keep the sweep and friction increments small even on a long render frame.
        int steps = (int)MathF.Ceiling(elapsed / MaximumStepSeconds);
        float seconds = elapsed / steps;
        for (int step = 0; step < steps; step++)
        {
            float fallHeight = Move(forward, input, sprint, canSprint, jump && step == 0, seconds, sprintDurationScale);
            AdvanceStride(forward, input != Vector2.Zero, aiming, seconds, fallHeight);
        }
    }

    private float Move(Vector3 forward, Vector2 input, bool sprint, bool canSprint, bool jump, float seconds,
        float sprintDurationScale)
    {
        _view.Advance(Stance, seconds);
        // While lowering, keep the eye and near plane inside the swept hull.
        float height = MathF.Max(HullHeight(Stance), _view.Height + NearPlane);
        Vector3 velocity = _motion.Velocity;
        _jumpCooldown = MathF.Max(0, _jumpCooldown - seconds);
        if (jump && Grounded && _jumpCooldown == 0)
        {
            velocity.Z = MathF.Sqrt(2 * Gravity * JumpHeight);
            _ground = default;
            _jumpCooldown = 0.5f;
        }

        bool grounded = Grounded;
        // Native sprint continuation at 0x22C50 does not require ground contact.
        // Keep the preview's grounded gate for a new sprint.
        bool eligible = canSprint && input.Y > 0 && Stance == WalkStance.Standing && (grounded || _sprinting);
        UpdateSprint(sprint, eligible, seconds, sprintDurationScale);
        if (grounded)
            velocity = ApplyFriction(velocity, seconds);

        if (input != Vector2.Zero)
        {
            Vector3 right = Vector3.Cross(forward, Vector3.UnitZ);
            Vector3 wish = forward * input.Y + right * (input.X * (_sprinting ? 0.667f : 1));
            if (grounded)
                wish = WalkMotion.AlongGround(wish, _ground.Normal);
            velocity = Accelerate(velocity, Vector3.Normalize(wish), grounded, seconds);
        }

        // The PS3 slide path at 0x29A98 sweeps with average vertical velocity.
        float verticalSpeed = velocity.Z;
        float halfGravity = grounded ? 0 : Gravity * seconds * 0.5f;
        velocity.Z -= halfGravity;
        var start = new WalkMotion(_motion.Feet, velocity);
        _motion = start.Move(_world, seconds, _ground.Normal, height, out _ground);
        if (!Grounded)
            _motion = _motion with { Velocity = _motion.Velocity - Vector3.UnitZ * halfGravity };

        float rise = _motion.Feet.Z - start.Feet.Z;
        if (grounded && Grounded && MathF.Abs(rise) > 2)
            _stepOffset -= rise;
        _stepOffset = Math.Clamp(_stepOffset, MathF.Max(-WalkMotion.StepHeight, NearPlane - _view.Height),
            height - _view.Height - NearPlane) * MathF.Exp(-seconds * 18);
        if (_motion.Feet.Z < _world.LowestPlayerSurface)
        {
            Reset();
            return 0;
        }

        // 0x24854 derives the equivalent drop before contact removes vertical speed.
        return !grounded && Grounded && verticalSpeed < 0 ? verticalSpeed * verticalSpeed / (2 * Gravity) - rise : 0;
    }

    private void AdvanceStride(Vector3 forward, bool moving, bool aiming, float seconds, float fallHeight)
    {
        GroundVelocity = Vector2.Zero;
        if (!Grounded) return;
        Vector3 velocity = _motion.Velocity;
        GroundVelocity = new Vector2(Vector3.Dot(velocity, forward),
            Vector3.Dot(velocity, Vector3.Cross(forward, Vector3.UnitZ)));
        float speed = GroundVelocity.Length();
        if (speed < 1) BobCycle = 0;
        // 0x24A58-0x24BB8 uses walk/run steps for short falls, even without movement input.
        if (fallHeight > 4)
        {
            EmitFootstep(fallHeight switch
            {
                >= 12 => FootstepKind.Land,
                >= 8 => FootstepKind.Run,
                _ => FootstepKind.Walk
            });
            return;
        }
        if (!moving || speed < 1) return;

        // 0x24BC8 uses the low byte of bobCycle. Retain fractions across desktop substeps.
        bool sprinting = Sprinting && speed >= 185;
        float rate = Stance switch
        {
            WalkStance.Prone => aiming ? 0.24f : 0.25f,
            WalkStance.Crouched => aiming ? 0.315f : 0.34f,
            _ when sprinting => 0.5f,
            _ => aiming || speed <= 60 ? 0.305f : 0.335f
        };
        float previous = BobCycle;
        BobCycle = (previous + speed / (StandingSpeed * SpeedScale) * rate * seconds * 1000) % 256;

        // 0x22EF8 checks bit 7 after adding 64. 0x21F58 gates loud MP steps
        // to standing movement; 0x21678 rejects NoSteps and untyped contacts.
        int changed = ((int)previous + 64) ^ ((int)BobCycle + 64);
        if ((changed & 0x80) == 0) return;
        if (Stance != WalkStance.Standing || aiming || speed < 60) return;
        EmitFootstep(sprinting ? FootstepKind.Sprint : speed >= 110 ? FootstepKind.Run : FootstepKind.Walk);
    }

    private void EmitFootstep(FootstepKind kind)
    {
        if ((_ground.SurfaceFlags & CollisionSurfaceFlags.NoSteps) != 0) return;
        MaterialSurfaceType surface = _ground.SurfaceFlags.GetMaterialSurfaceType();
        if (surface is <= MaterialSurfaceType.Default or >= MaterialSurfaceType.Count) return;
        Footstep?.Invoke(surface, kind);
    }

    private void UpdateSprint(bool buttonHeld, bool eligible, float seconds, float durationScale)
    {
        // 0x1C3C8 scales the limit by WeaponDef +0x2FC, capped at 16383 ms.
        // 0x22A08 spends and restores actual elapsed time regardless of the weapon.
        float remaining = MathF.Min(_sprintRemaining, SprintTime * durationScale);
        // TU1.14 0x215D0 sets this latch when sprint ends with button 2 held;
        // 0x22BF0 clears it only after button release, before the next start.
        if (!buttonHeld) _sprintButtonUpRequired = false;
        bool wasSprinting = _sprinting;
        _sprinting = buttonHeld && eligible && !_sprintButtonUpRequired && remaining > (wasSprinting ? 0 : 1);
        if (wasSprinting && !_sprinting && buttonHeld) _sprintButtonUpRequired = true;
        _sprintRemaining = _sprinting ? MathF.Max(0, remaining - seconds) :
            MathF.Min(MaxSprintTime, _sprintRemaining + seconds);
    }

    private static Vector3 ApplyFriction(Vector3 velocity, float seconds)
    {
        float speed = new Vector2(velocity.X, velocity.Y).Length();
        if (speed < 1)
            return Vector3.Zero;

        float loss = MathF.Max(speed, StopSpeed) * Friction * seconds;
        return velocity * MathF.Max(0, 1 - loss / speed);
    }

    private Vector3 Accelerate(Vector3 velocity, Vector3 direction, bool grounded, float seconds)
    {
        // 0x26980 adds only the speed missing along the wish direction.
        float target = StandingSpeed * SpeedScale;
        float missing = target - Vector3.Dot(velocity, direction);
        if (missing <= 0)
            return velocity;

        // 0x29504 selects a ground factor by stance. Air uses 1 at 0x26BE4.
        float acceleration = !grounded ? 1 : Stance switch
        {
            WalkStance.Prone => 19,
            WalkStance.Crouched => 12,
            _ => 9
        };
        return velocity + direction * MathF.Min(missing, acceleration * MathF.Max(target, StopSpeed) * seconds);
    }
}
