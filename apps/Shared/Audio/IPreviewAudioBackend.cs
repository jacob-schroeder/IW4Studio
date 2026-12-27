namespace IW4.Desktop.Audio;

internal interface IPreviewAudioBackend : IDisposable
{
    bool IsSupported { get; }
    string? UnavailableReason { get; }
    PreparedSound Prepare(byte[] audio);
    // A full graph is temporary. Spatial loops can try again when a voice is released.
    PreviewVoice? TryPlay(PreparedSound sound, int startFrame, bool looping, float volume, float pan, float pitch);
}
