using IW4.Desktop.Audio;
using IW4.Game.Assets.Sound;

namespace IW4.Studio.Desktop.Rendering.Audio;

// The dispatcher owns the cache. A burst can share one pending decode and play the
// same immutable sample on several independent nodes in the fixed audio graph.
internal sealed class LiveSoundSamples : IDisposable
{
    private const int MaxSamples = 96;
    private const long MaxDecodedBytes = 64L * 1024 * 1024;
    private readonly MacAudioPreviewBackend _backend = new();
    private readonly Dictionary<LoadedSound, Task<PreparedSound>> _pending = [];
    private readonly LinkedList<(LoadedSound Sound, PreparedSound Sample)> _recent = [];
    private long _bytes;

    internal async ValueTask<PreparedSound> PrepareAsync(LoadedSound sound, SemaphoreSlim decoders,
        CancellationToken token)
    {
        for (var node = _recent.Last; node is not null; node = node.Previous)
        {
            if (node.Value.Sound != sound) continue;
            _recent.Remove(node);
            _recent.AddLast(node);
            return node.Value.Sample;
        }
        if (_pending.TryGetValue(sound, out var pending)) return await pending;

        Task<PreparedSound> decode = DecodeAsync(sound, decoders, token);
        _pending.Add(sound, decode);
        try
        {
            return await decode;
        }
        finally
        {
            _pending.Remove(sound);
        }
    }

    private async Task<PreparedSound> DecodeAsync(LoadedSound sound, SemaphoreSlim decoders, CancellationToken token)
    {
        await decoders.WaitAsync(token);
        try
        {
            var sample = await Task.Run(() =>
            {
                if (sound.PhysicalDataMemory is not { Length: > 0 and <= SoundFile.MaxInMemoryPayloadBytes } data)
                    throw new InvalidDataException("Missing or oversized MP3 sample.");
                return _backend.Prepare(data.ToArray());
            }, token);
            if (token.IsCancellationRequested)
            {
                sample.DisposeNative();
                token.ThrowIfCancellationRequested();
            }

            // Playing nodes keep their own references when an older sample leaves the cache.
            while ((_bytes + sample.DecodedBytes > MaxDecodedBytes || _recent.Count >= MaxSamples) &&
                _recent.First is { } oldest)
            {
                _recent.RemoveFirst();
                _bytes -= oldest.Value.Sample.DecodedBytes;
            }
            _recent.AddLast((sound, sample));
            _bytes += sample.DecodedBytes;
            return sample;
        }
        finally
        {
            decoders.Release();
        }
    }

    internal PreviewVoice Play(PreparedSound sample, int startFrame, float volume, float pan, float pitch) =>
        _backend.TryPlay(sample, startFrame, false, volume, pan, Math.Clamp(pitch, 0.5f, 2))
        ?? throw new InvalidOperationException("All prepared sound preview voices are in use.");

    public void Dispose()
    {
        _backend.Dispose();
        foreach (var entry in _recent) entry.Sample.DisposeNative();
        _recent.Clear();
    }
}
