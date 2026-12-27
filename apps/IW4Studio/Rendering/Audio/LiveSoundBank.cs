using IW4.Desktop.Audio;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Render.EditorPreview;
using IW4.Render.Navigation;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Editors.Sound;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering.Audio;

// Alias history and prepared players belong to one preview and its loaded zone providers.
internal sealed class LiveSoundBank(FastFileWorkspace workspace, Action<string>? diagnostic) : IDisposable
{
    private const int MaxIdlePlayers = 12;
    private readonly XAssetPool _pool = workspace.LoadedZone.Context.AssetPool;
    private readonly SoundPreviewRandom _random = new();
    private readonly Dictionary<SoundAliasListAsset, SoundAliasPicker> _pickers = [];
    private readonly HashSet<string> _reported = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<SoundFile> _failed = [];
    private readonly List<(SoundFile File, SoundPreviewPlayer Player)> _idle = [];
    private readonly SemaphoreSlim _decoders = new(2);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int[] _channelLimits = LoadChannelLimits(workspace.LoadedZone.Context.AssetPool);

    internal ReadOnlySpan<int> ChannelLimits => _channelLimits;
    internal LiveSoundSamples Samples { get; } = new();

    private static int[] LoadChannelLimits(XAssetPool pool)
    {
        // PS3 0x335220 indexes voiceCount/maxVoices by the six-bit entity channel.
        // channels.def supplies the rows in index order, with an optional sixth field.
        var limits = new int[64];
        Array.Fill(limits, 64);
        if (!pool.TryResolve(XAssetType.RawFile, "soundaliases/channels.def", out RawFileAsset? file) ||
            file is null || !MapRenderCanonicalRawFileTextDecoder.TryDecode(file, 64 * 1024, out string text, out _, out _))
            return limits;

        int channel = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var row = line.Trim();
            if (row.IsEmpty || row[0] == '#') continue;
            string[] fields = row.ToString().Split(',');
            if (fields.Length >= 6 && int.TryParse(fields[5], out int limit) && limit is >= 0 and <= 64)
                limits[channel] = limit;
            if (++channel == limits.Length) break;
        }
        return limits;
    }

    internal string FootstepAlias(MaterialSurfaceType surface, FootstepKind kind)
    {
        string prefix = kind switch
        {
            FootstepKind.Land => "land_plr",
            FootstepKind.Sprint => "step_sprint_plr",
            FootstepKind.Run => "step_run_plr",
            _ => "step_walk_plr"
        };
        return SurfaceAlias(_pool, prefix, surface);
    }

    internal static string SurfaceAlias(XAssetPool pool, string prefix, MaterialSurfaceType surface)
    {
        string name = prefix + "_" + surface.ToString().ToLowerInvariant();
        return pool.TryResolve(XAssetType.Sound, name, out SoundAliasListAsset? asset) && asset?.Aliases.Count > 0
            ? name : prefix + "_default";
    }

    internal LiveSoundVoice? Select(string name, bool? loop, double start)
    {
        if (!_pool.TryResolve(XAssetType.Sound, name, out SoundAliasListAsset? asset) ||
            asset is null || asset.Aliases.Count == 0)
        {
            Report(name, "No loaded sound alias.");
            return null;
        }
        SndAlias alias;
        try
        {
            if (!_pickers.TryGetValue(asset, out var picker))
            {
                SoundAliasPicker.Validate(asset.Aliases);
                _pickers.Add(asset, picker = new SoundAliasPicker(asset.Aliases));
            }
            alias = asset.Aliases[picker.Select(_random)];
        }
        catch (InvalidDataException error)
        {
            Report(name, error.Message);
            return null;
        }

        // PS3 0x10A600 fixes up a row array. Playback reads its first file.
        if (alias.SoundFiles.Count == 0 || alias.SoundFiles[0].Exists != 1)
        {
            Report(name, "Missing sound file.");
            return null;
        }
        if (_failed.Contains(alias.SoundFiles[0])) return null;
        float volume = float.Lerp(alias.VolumeMin, alias.VolumeMax, _random.NextValue());
        float pitch = float.Lerp(alias.PitchMin, alias.PitchMax, _random.NextValue());
        if (!float.IsFinite(volume) || volume <= 0 || !float.IsFinite(pitch) || pitch <= 0) return null;
        var playback = new SoundEmitterPlayback(loop ?? alias.Flags.IsLooping,
            Math.Clamp(volume, 0, 1), pitch, alias.DistanceMin, alias.DistanceMax,
            alias.Flags.EntityChannelIndex, alias.Flags.EnforcesDistanceGate, alias.VolumeFalloffCurve);
        LoadedSound? loaded = alias.SoundFiles[0].Loaded?.LoadedSound;
        if (alias.Flags.UsesRandomStartPosition && loaded is not null) loaded = Resolve(loaded);
        double fraction = _random.StartFraction(alias, loaded);
        return new LiveSoundVoice(asset, alias, playback, start + Math.Max(0, alias.StartDelay), fraction);
    }

    internal void Prepare(LiveSoundVoice voice)
    {
        for (int i = _idle.Count - 1; i >= 0; i--)
        {
            if (_idle[i].File != voice.File) continue;
            SoundPreviewPlayer player = _idle[i].Player;
            _idle.RemoveAt(i);
            voice.Player = player;
            return;
        }
        voice.Loading = true;
        _ = PrepareAsync(voice, _lifetime.Token);
    }

    private async Task PrepareAsync(LiveSoundVoice voice, CancellationToken token)
    {
        try
        {
            // Loaded one-shots use the sample path, including impacts with overlapping tails.
            if (!voice.Looping && voice.File.Loaded?.LoadedSound is { } sound)
            {
                var sample = await Samples.PrepareAsync(Resolve(sound), _decoders, token);
                if (!token.IsCancellationRequested && !voice.Retired)
                    voice.Sample = sample;
                return;
            }
            await _decoders.WaitAsync(token);
            try
            {
                if (voice.Retired || voice.Gain <= 0 || _failed.Contains(voice.File)) return;
                var player = await Task.Run(() => Load(voice.Asset, voice.File, token), token);
                if (token.IsCancellationRequested || voice.Retired || voice.Gain <= 0)
                    player.Dispose();
                else
                    voice.Player = player;
            }
            finally
            {
                _decoders.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The preview closed while this MP3 was queued.
        }
        catch (Exception error) when (IsAudioError(error))
        {
            _failed.Add(voice.File);
            if (!token.IsCancellationRequested)
                Report(voice.Asset.AliasName, error.Message);
        }
        finally
        {
            voice.Loading = false;
            if (_failed.Contains(voice.File)) voice.Retired = true;
        }
    }

    private LoadedSound Resolve(LoadedSound sound) =>
        sound.Name is { Length: > 0 } name &&
        _pool.TryResolve(XAssetType.LoadedSound, name, out LoadedSound? registered) && registered is not null
            ? registered : sound;

    private SoundPreviewPlayer Load(SoundAliasListAsset asset, SoundFile file, CancellationToken token)
    {
        ReadOnlyMemory<byte> data;
        if (file.Streamed is { } stream)
        {
            if (!workspace.TryGetSoundPayloadResolver(asset, out var resolver, out string reason) ||
                !resolver.TryResolvePayload(stream, out byte[] bytes, out reason))
                throw new InvalidDataException(reason);
            data = bytes;
        }
        else if (file.Loaded?.LoadedSound is { } loaded)
            data = Resolve(loaded).PhysicalDataMemory ?? ReadOnlyMemory<byte>.Empty;
        else throw new InvalidDataException("Missing MP3 payload.");

        token.ThrowIfCancellationRequested();
        if (data.IsEmpty || data.Length > SoundFile.MaxInMemoryPayloadBytes)
            throw new InvalidDataException("Missing or oversized sound payload.");
        return new SoundPreviewPlayer(data.Span, enableRate: true);
    }

    internal void Release(LiveSoundVoice voice, bool reuse)
    {
        voice.Retired = true;
        if (voice.Player is not { } active) return;
        voice.Player = null;
        if (!reuse || active is not SoundPreviewPlayer player)
        {
            active.Dispose();
            return;
        }
        if (_idle.Count == MaxIdlePlayers)
        {
            _idle[0].Player.Dispose();
            _idle.RemoveAt(0);
        }
        _idle.Add((voice.File, player));
    }

    internal void Report(string? name, string reason)
    {
        if (_reported.Add(name ?? string.Empty))
            diagnostic?.Invoke($"Sound '{name}' - {reason}");
    }

    internal static bool IsAudioError(Exception error) => error is IOException or InvalidDataException or
        InvalidOperationException or ArgumentException or OverflowException or NotSupportedException or
        UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        Samples.Dispose();
        foreach (var (_, player) in _idle) player.Dispose();
        _idle.Clear();
    }
}
