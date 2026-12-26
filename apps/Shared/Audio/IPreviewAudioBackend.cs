namespace IW4.Desktop.Audio;

internal interface IPreviewAudioBackend : IDisposable
{
    bool IsSupported { get; }
    string? UnavailableReason { get; }
    PreparedSound Prepare(byte[] audio);
    PreviewVoice Play(PreparedSound sound, bool looping, float volume, float pan, float pitch);
}
