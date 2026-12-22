using IW4.Game.Database;

namespace IW4.Loaders.IO;

public sealed class SysFileHandle : IDisposable
{
    Stream? source;

    public SysFileHandle(Stream handle, int startOffset)
    {
        source = handle ?? throw new ArgumentNullException(nameof(handle));
        if (!source.CanRead) throw new ArgumentException("The SysFile handle must be readable.", nameof(handle));
        File = new(startOffset);
    }

    public SysFile File { get; }
    public Stream Handle => Volatile.Read(ref source) ?? throw new ObjectDisposedException(nameof(SysFileHandle));
    public void Dispose() => Interlocked.Exchange(ref source, null)?.Dispose();
}
