using IW4.Game.Assets.Weapon;
using Slot = IW4.Game.Assets.Weapon.WeaponAnimationSlot;

namespace IW4.Render.Navigation;

// The simulation decides when an action actually happens, including burst shots and
// interrupted reloads. The desktop player resolves the corresponding sound files.
internal sealed class WalkWeaponSounds(WeaponPrimarySoundFields sounds)
{
    private readonly Dictionary<Slot, List<(float Time, string Alias)>> _markers = [];
    private bool _firing;

    internal event Action<string>? Triggered;
    private string? FireAlias => Player(sounds.FireSoundPlayer, sounds.FireSound);
    internal string? FireLoop => _firing ? Player(sounds.FireLoopSoundPlayer, sounds.FireLoopSound) : null;

    internal void Reset() => _firing = false;

    internal void AddMarker(Slot slot, float time, string alias)
    {
        if (!_markers.TryGetValue(slot, out var markers))
            _markers.Add(slot, markers = []);
        markers.Add((time, alias));
    }

    internal void Start(Slot slot, bool empty)
    {
        switch (slot)
        {
            case Slot.Fire or Slot.LastShot or Slot.AdsFire or Slot.AdsLastShot:
                _firing = true;
                string? last = empty ? Player(sounds.FireLastSoundPlayer, sounds.FireLastSound) : null;
                Play(last ?? FireAlias);
                break;
            case Slot.Reload:
                Play(Player(sounds.ReloadSoundPlayer, sounds.ReloadSound));
                break;
            case Slot.ReloadEmpty:
                Play(Player(sounds.ReloadEmptySoundPlayer, sounds.ReloadEmptySound)
                     ?? Player(sounds.ReloadSoundPlayer, sounds.ReloadSound));
                break;
            case Slot.ReloadStart:
                Play(Player(sounds.ReloadStartSoundPlayer, sounds.ReloadStartSound));
                break;
            case Slot.ReloadEnd:
                Play(Player(sounds.ReloadEndSoundPlayer, sounds.ReloadEndSound));
                break;
        }
    }

    internal void DryFire() => Play(Player(sounds.EmptyFireSoundPlayer, sounds.EmptyFireSound));

    internal void StopFire()
    {
        if (!_firing) return;
        _firing = false;
        Play(Player(sounds.FireStopSoundPlayer, sounds.FireStopSound));
    }

    internal void Aim(float previous, float current)
    {
        if (current > previous)
            Advance(Slot.AdsUp, previous == 0 ? -1 : previous, current, 1);
        else if (current < previous)
            Advance(Slot.AdsDown, previous == 1 ? -1 : 1 - previous, 1 - current, 1);
    }

    internal void Advance(Slot slot, double previous, double current, double duration)
    {
        if (!_markers.TryGetValue(slot, out var markers)) return;
        foreach (var (time, alias) in markers)
        {
            double at = time * duration;
            if (previous < at && at <= current)
                Play(alias);
        }
    }

    private void Play(string? alias)
    {
        if (!string.IsNullOrWhiteSpace(alias)) Triggered?.Invoke(alias);
    }

    private static string? Player(WeaponSoundAliasField player, WeaponSoundAliasField world) =>
        string.IsNullOrWhiteSpace(player.Name) ? world.Name : player.Name;
}
