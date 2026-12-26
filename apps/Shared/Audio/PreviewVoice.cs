namespace IW4.Desktop.Audio;

internal abstract class PreviewVoice : IDisposable
{
    internal abstract bool HasEnded { get; }
    internal abstract void Play();
    internal abstract void Pause();
    internal abstract void SetVolume(float volume);
    internal abstract void SetPan(float pan);
    public abstract void Dispose();
}
