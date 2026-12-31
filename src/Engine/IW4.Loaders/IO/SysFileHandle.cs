using IW4.Game.Database;

namespace IW4.Loaders.IO;

public sealed class SysFileHandle : IDisposable
{
    private readonly Lock readGate = new();
    Stream? source;

    public SysFileHandle(Stream handle, int startOffset)
    {
        source = handle ?? throw new ArgumentNullException(nameof(handle));
        if (!source.CanRead) throw new ArgumentException("The SysFile handle must be readable.", nameof(handle));
        File = new(startOffset);
    }

    public SysFile File { get; }
    public Stream Handle => Volatile.Read(ref source) ?? throw new ObjectDisposedException(nameof(SysFileHandle));

    // A batch can read ahead while a deferred payload revisits an earlier frame.
    // Seek and read together so both use the same open file and logical origin.
    internal void ReadExactlyAt(int offset, Span<byte> destination)
    {
        lock (readGate)
        {
            var stream = Handle;
            long position = File.StartOffset + (long)offset;
            if (stream.Position != position) stream.Position = position;
            stream.ReadExactly(destination);
        }
    }

    public void Dispose() => Interlocked.Exchange(ref source, null)?.Dispose();
}
