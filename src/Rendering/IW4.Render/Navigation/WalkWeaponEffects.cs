using System.Numerics;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Weapon;
using IW4.Render.Collision;
using IW4.Render.EditorPreview;
using IW4.Render.SceneBuilding;
using IW4.Render.Transforms;

namespace IW4.Render.Navigation;

// Triggered by the weapon simulation, presented on the same clock as the map FX and mixer.
internal sealed class WalkWeaponEffects(WeaponDef definition, FxSpritePreview? flash,
    (FxSpritePreview? Effect, string Alias)[] impacts)
{
    private const int MaxActiveEffects = 128;
    private readonly List<MapFxPlacement> _active = [];
    private readonly List<MapFxSoundEvent> _sounds = [];
    private readonly List<float> _shots = [];
    private int _sequence;
    private double _previous = -1;

    internal XModelRenderScene? Materials { get; init; }
    internal Matrix4x4? Muzzle { get; private set; }
    internal IReadOnlyList<string> Diagnostics { get; init; } = [];
    internal IReadOnlyList<MapFxPlacement> Placements => _active;
    internal IReadOnlyList<MapFxSoundEvent> Sounds => _sounds;

    internal void Reset()
    {
        _shots.Clear();
        _active.Clear();
        Muzzle = null;
        _sounds.Clear();
        _previous = -1;
    }

    internal void Fire(float spread) => _shots.Add(spread);

    internal void Update(RenderCamera camera, MapCollisionWorld? world, Matrix4x4? flashTag, double time)
    {
        _sounds.Clear();
        Expire();
        if (_active.Count == 0 && _shots.Count == 0) return;

        Vector3 eye = RenderCoordinateConverter.RenderToGamePosition(camera.Position);
        Vector3 forward = RenderCoordinateConverter.RenderToGameUnitDirection(camera.Forward);
        Vector3 right = RenderCoordinateConverter.RenderToGameUnitDirection(camera.Right);
        Vector3 up = RenderCoordinateConverter.RenderToGameUnitDirection(camera.Up);
        if (flash is not null && flashTag is { } tag)
        {
            var axes = Matrix4x4.Create(new Vector4(forward, 0), new Vector4(-right, 0),
                new Vector4(up, 0), new Vector4(eye, 1));
            Muzzle = tag * axes;
        }

        foreach (float spread in _shots)
        {
            if (flash is not null && Muzzle is { } muzzle)
            {
                Vector3 origin = muzzle.Translation;
                muzzle.Translation = Vector3.Zero;
                Add(flash, origin, muzzle, time, attached: true);
            }
            if (world is not null && impacts.Length > 0)
                TraceShot(world, eye, forward, right, up, spread, time);
        }
        _shots.Clear();
        foreach (var placement in _active)
            placement.Definition.CollectSoundEvents(_previous, time, placement.DelayMilliseconds,
                placement.Origin, placement.Orientation, (uint)placement.SourceIndex, _sounds);
        _previous = time;
    }

    private void TraceShot(MapCollisionWorld world, Vector3 eye, Vector3 forward, Vector3 right,
        Vector3 up, float spread, double time)
    {
        // TU1.14 0x16556C and 0x338E0 select the single or spread trace.
        bool shotgun = definition.WeaponClass == WeaponClass.Spread && definition.TailFlags.BulletExplosiveDamage == 0;
        int pellets = shotgun ? Math.Clamp(definition.Ammo.ShotCount, 1, 64) : 1;
        float range = shotgun && definition.MinDamageRange is > 0 and < float.PositiveInfinity
            ? definition.MinDamageRange : 8192;
        // 0x165594-0x1655B0 warms the primary-hand seed four times.
        // Use the preview clock in place of the game's command timestamp.
        uint seed = (uint)time;
        for (int i = 0; i < 4; i++) NextRandom(ref seed);
        for (int i = 0; i < pellets; i++)
        {
            // 0x1648B0 offsets the far plane along view right and up.
            float angle = NextRandom(ref seed) * MathF.Tau;
            float radius = NextRandom(ref seed) * spread;
            Vector3 direction = forward + radius * (MathF.Cos(angle) * right + MathF.Sin(angle) * up);
            Vector3 end = eye + range * direction;
            MapCollisionHit hit = world.TraceBullet(eye, end);
            if (hit.StartSolid || hit.Fraction >= 1 || hit.Normal == Vector3.Zero ||
                (hit.SurfaceFlags & (CollisionSurfaceFlags.Sky | CollisionSurfaceFlags.NoImpact)) != 0)
                continue;

            int surface = (int)hit.SurfaceFlags.GetMaterialSurfaceType();
            var (effect, alias) = impacts[surface < impacts.Length ? surface : 0];
            Vector3 origin = Vector3.Lerp(eye, end, hit.Fraction);
            _sounds.Add(new MapFxSoundEvent(alias, origin, time, double.PositiveInfinity));
            if (effect is not null)
                Add(effect, origin, FxSpritePreview.DirectionAxis(hit.Normal), time);
        }
    }

    // 0x22288 and 0x223B8 sample the upper fifteen bits.
    private static float NextRandom(ref uint seed)
    {
        seed = unchecked(seed * 214013u + 2531011u);
        return (seed >> 17) / 32768f;
    }

    private void Add(FxSpritePreview effect, Vector3 origin, Matrix4x4 orientation, double time, bool attached = false)
    {
        if (_active.Count == MaxActiveEffects) _active.RemoveAt(0);
        _active.Add(new MapFxPlacement(++_sequence, origin, orientation, time, Vector3.One, effect)
        {
            AttachedToMuzzle = attached
        });
    }

    private void Expire()
    {
        // Keep the last sound window intact. Weapon one-shots cannot own endless loops.
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var placement = _active[i];
            double duration = placement.Definition.IsLooping ? 1000 : placement.Definition.DurationMilliseconds;
            if (_previous - placement.DelayMilliseconds >= duration) _active.RemoveAt(i);
        }
    }
}
