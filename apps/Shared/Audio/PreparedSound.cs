namespace IW4.Desktop.Audio;

internal sealed class PreparedSound
{
    private int _disposed;
    internal object NativeBuffer { get; }
    internal long DecodedBytes { get; }
    internal double Duration { get; }

    internal PreparedSound(object nativeBuffer, long decodedBytes, double duration)
    {
        NativeBuffer = nativeBuffer;
        DecodedBytes = decodedBytes;
        Duration = duration;
        GC.AddMemoryPressure(decodedBytes);
    }

    ~PreparedSound() => DisposeNative();
    internal void DisposeNative()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (NativeBuffer is IDisposable disposable) disposable.Dispose();
        GC.RemoveMemoryPressure(DecodedBytes);
        GC.SuppressFinalize(this);
    }
}
