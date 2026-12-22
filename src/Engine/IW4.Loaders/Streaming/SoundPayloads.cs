using IW4.Runtime.Assets.Sound;
using IW4.Game.Assets.Sound;
using IW4.Streaming.Sound;

namespace IW4.Loaders.Streaming.Sound;

public sealed class StreamedSoundPayloadResolver : ISoundPayloadResolver
{
    readonly StreamedSoundResolver source;

    public StreamedSoundPayloadResolver(StreamedSoundResolver streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        source = streams;
    }

    public bool TryResolvePayload(StreamedSound sound, out byte[] payload, out string reason) =>
        source.TryReadPayload(sound, out payload, out reason);
}
