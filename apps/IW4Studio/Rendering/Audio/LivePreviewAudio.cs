using System.Numerics;
using IW4.Game.Assets.Material;
using IW4.Render;
using IW4.Render.Navigation;
using IW4.Render.SceneBuilding;
using IW4.Render.Transforms;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering.Audio;

// All timestamps share the map renderer's clock. Only the listener moves with the camera.
internal sealed class LivePreviewAudio(MapRenderScene scene, FastFileWorkspace workspace,
    Action<string>? diagnostic) : IDisposable
{
    private const int MapVoiceLimit = 16;
    private const int PlayerVoiceLimit = 8;
    private readonly LiveSoundBank _bank = new(workspace, diagnostic);
    private readonly List<LiveSoundVoice> _voices = [];
    private readonly List<MapFxSoundEvent> _events = [];
    private MapWalkMovement? _movement;
    private WalkWeaponSounds? _weapon;
    private string? _fireLoop;
    private Vector3 _listener;
    private double _time = -1;
    private bool _suspended;

    internal void TrackPlayer(MapWalkMovement? movement, WalkWeaponSounds? weapon)
    {
        if (_movement == movement && _weapon == weapon) return;
        if (_movement is not null) _movement.Footstep -= PlayFootstep;
        if (_weapon is not null) _weapon.Triggered -= PlayPlayerSound;
        for (int i = _voices.Count - 1; i >= 0; i--)
            if (_voices[i].PlayerSound) Stop(i);
        _fireLoop = null;
        _movement = movement;
        _weapon = weapon;
        if (movement is not null) movement.Footstep += PlayFootstep;
        if (weapon is not null) weapon.Triggered += PlayPlayerSound;
    }

    internal void SetSuspended(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;
        if (!suspended) return;
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            LiveSoundVoice voice = _voices[i];
            if (voice.Looping && !voice.PlayerSound)
                voice.Pause();
            else
                Stop(i);
        }
        _fireLoop = null;
    }

    internal void Update(RenderCamera camera, double milliseconds, WalkWeaponEffects? weaponEffects)
    {
        double previous = _time;
        _time = milliseconds;
        _listener = RenderCoordinateConverter.RenderToGamePosition(camera.Position);
        if (previous < 0)
            foreach (var source in scene.MapSounds)
                Start(source.AliasName, source.Origin, 0, loop: true);

        if (_suspended) return;

        if (_fireLoop != _weapon?.FireLoop)
        {
            for (int i = _voices.Count - 1; i >= 0; i--)
                if (_voices[i].FireLoop) Stop(i);
            _fireLoop = _weapon?.FireLoop;
            if (_fireLoop is not null)
                Start(_fireLoop, null, _time, loop: true, playerSound: true);
        }

        scene.CollectFxSoundEvents(previous, milliseconds, _events);
        if (weaponEffects is not null) _events.AddRange(weaponEffects.Sounds);
        foreach (var sound in _events)
            Start(sound.AliasName, sound.Origin, sound.StartMilliseconds, sound.EndMilliseconds);

        int audible = 0;
        foreach (LiveSoundVoice voice in _voices)
        {
            voice.UpdateGain(_listener);
            if (voice.Gain > 0) audible++;
        }
        if (audible > Math.Min(MapVoiceLimit, PlayerVoiceLimit))
            _voices.Sort(ComparePriority);

        // Release displaced voices before scheduling any new buffers on the fixed graph.
        SelectVoices();
        Vector3 right = RenderCoordinateConverter.RenderToGameUnitDirection(camera.Right);
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            LiveSoundVoice voice = _voices[i];
            if (voice.Gain <= 0 || voice.Retired) continue;
            try
            {
                if (voice.Player is null && voice.Sample is null && !voice.Loading)
                    _bank.Prepare(voice);
                voice.Update(_time, _listener, right, _bank.Samples);
            }
            catch (Exception error) when (LiveSoundBank.IsAudioError(error))
            {
                _bank.Report(voice.Asset.AliasName, error.Message);
                Stop(i);
            }
        }
    }

    private void SelectVoices()
    {
        Span<int> remaining = stackalloc int[_bank.ChannelLimits.Length];
        _bank.ChannelLimits.CopyTo(remaining);
        int mapCount = 0, playerCount = 0;
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            LiveSoundVoice voice = _voices[i];
            if (voice.Retired || (voice.Looping && voice.End <= _time))
            {
                Stop(i);
                continue;
            }

            try
            {
                if (voice.Finished)
                {
                    Stop(i, reuse: voice.PlayerSound);
                    if (voice.Chain is { Length: > 0 } chain &&
                        !string.Equals(chain, voice.Asset.AliasName, StringComparison.OrdinalIgnoreCase))
                        Start(chain, voice.Origin, _time, voice.End, playerSound: voice.PlayerSound);
                    continue;
                }
                bool available = voice.PlayerSound ? playerCount < PlayerVoiceLimit : mapCount < MapVoiceLimit;
                if (voice.Gain <= 0 || !available || remaining[voice.Channel] == 0)
                {
                    if (voice.Looping)
                        voice.Deactivate();
                    else
                        Stop(i);
                    continue;
                }
                remaining[voice.Channel]--;
                if (voice.PlayerSound) playerCount++;
                else mapCount++;
            }
            catch (Exception error) when (LiveSoundBank.IsAudioError(error))
            {
                _bank.Report(voice.Asset.AliasName, error.Message);
                Stop(i);
            }
        }
    }

    // The mixer visits the highest priority first. Keep the ambience and automatic
    // fire loop, then prefer the loudest map sounds and the most recent shots.
    private static int ComparePriority(LiveSoundVoice left, LiveSoundVoice right)
    {
        if (left.PlayerSound != right.PlayerSound) return left.PlayerSound.CompareTo(right.PlayerSound);
        if (left.PlayerSound) return left.FireLoop != right.FireLoop
            ? left.FireLoop.CompareTo(right.FireLoop)
            : left.ReadyAt.CompareTo(right.ReadyAt);
        if (left.Origin.HasValue != right.Origin.HasValue)
            return right.Origin.HasValue.CompareTo(left.Origin.HasValue);
        int gain = left.Gain.CompareTo(right.Gain);
        return gain != 0 ? gain : left.ReadyAt.CompareTo(right.ReadyAt);
    }

    private void PlayFootstep(MaterialSurfaceType surface, FootstepKind kind)
    {
        if (!_suspended)
            PlayPlayerSound(_bank.FootstepAlias(surface, kind));
    }

    private void PlayPlayerSound(string alias)
    {
        if (!_suspended)
            Start(alias, null, _time, loop: false, playerSound: true);
    }

    private void Start(string alias, Vector3? origin, double start, double end = double.PositiveInfinity,
        bool? loop = null, bool playerSound = false)
    {
        // PS3 secondary aliases are separate selections with their own delay and volume.
        for (int depth = 0; depth < 11; depth++)
        {
            var voice = _bank.Select(alias, loop, start);
            if (voice is null) return;
            voice.Origin = origin;
            voice.End = end;
            voice.PlayerSound = playerSound;
            voice.FireLoop = playerSound && loop == true;
            if (!voice.Looping || end > _time)
                _voices.Add(voice);
            if (voice.Secondary is not { Length: > 0 } secondary) return;
            alias = secondary;
        }
    }

    private void Stop(int index, bool reuse = false)
    {
        _bank.Release(_voices[index], reuse);
        _voices.RemoveAt(index);
    }

    public void Dispose()
    {
        TrackPlayer(null, null);
        foreach (LiveSoundVoice voice in _voices) _bank.Release(voice, false);
        _voices.Clear();
        _bank.Dispose();
    }
}
