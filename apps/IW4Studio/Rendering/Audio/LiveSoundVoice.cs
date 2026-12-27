using System.Numerics;
using IW4.Desktop.Audio;
using IW4.Game.Assets.Sound;
using IW4.Studio.Desktop.Editors.Sound;

namespace IW4.Studio.Desktop.Rendering.Audio;

internal sealed class LiveSoundVoice(SoundAliasListAsset asset, SndAlias alias, SoundEmitterPlayback profile,
    double readyAt, double startFraction)
{
    private float _volume = -1;
    private float _pan = float.NaN;
    private bool _playing;

    internal SoundAliasListAsset Asset => asset;
    internal SoundFile File => alias.SoundFiles[0];
    internal string? Secondary => alias.SecondaryAliasName;
    internal string? Chain => alias.ChainAliasName;
    internal bool Looping => profile.Looping;
    internal Vector3? Origin { get; set; }
    internal double End { get; set; }
    internal bool PlayerSound { get; set; }
    internal bool FireLoop { get; set; }
    internal byte Channel => profile.Channel;
    internal PreviewVoice? Player { get; set; }
    internal PreparedSound? Sample { get; set; }
    internal bool Loading { get; set; }
    internal bool Retired { get; set; }
    internal bool Finished => _playing && !Looping && Player?.HasEnded == true;
    internal float Gain { get; private set; }
    internal double ReadyAt => readyAt;

    internal void UpdateGain(Vector3 listener)
    {
        Gain = Origin is { } origin ? profile.Gain(Vector3.Distance(origin, listener)) : profile.Volume;
        if (!float.IsFinite(Gain)) Gain = 0;
    }

    internal void Update(double now, Vector3 listener, Vector3 right, LiveSoundSamples samples)
    {
        if (now < readyAt) return;
        Vector3 offset = Origin.GetValueOrDefault(listener) - listener;
        float distance = offset.Length();
        float pan = distance > 0.001f ? Vector3.Dot(offset, right) / distance : 0;
        if (Sample is { } sample)
        {
            Player = samples.Play(sample, sample.StartFrame(startFraction), Gain, pan, profile.Pitch);
            Sample = null;
            _volume = Gain;
            _pan = pan;
            _playing = true;
            return;
        }
        if (Player is not { } player) return;
        if (_volume < 0 && player is SoundPreviewPlayer stream)
        {
            stream.SetStartFraction(startFraction);
            stream.SetNumberOfLoops(Looping ? -1 : 0);
            stream.SetRate(profile.Pitch);
        }
        if (Gain != _volume) player.SetVolume(Gain);
        if (pan != _pan) player.SetPan(pan);
        _volume = Gain;
        _pan = pan;
        if (_playing) return;
        player.Play();
        _playing = true;
    }

    internal void Pause()
    {
        if (!_playing) return;
        Player?.Pause();
        _playing = false;
    }

    internal void Deactivate()
    {
        Gain = 0;
        Player?.Dispose();
        Player = null;
        _playing = false;
        _volume = -1;
        _pan = float.NaN;
    }
}
