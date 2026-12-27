namespace IW4.Desktop.Audio;

internal sealed class PreparedSound
{
    internal const int SampleRate = 48000;
    internal const int BytesPerFrame = 2 * sizeof(float);
    private int _disposed;
    internal object NativeBuffer { get; }
    internal int DecodedBytes { get; }
    internal int FrameCount => DecodedBytes / BytesPerFrame;

    internal PreparedSound(object nativeBuffer, int decodedBytes)
    {
        NativeBuffer = nativeBuffer;
        DecodedBytes = decodedBytes;
        GC.AddMemoryPressure(decodedBytes);
    }

    internal int StartFrame(double fraction) => Math.Clamp((int)(fraction * FrameCount), 0, FrameCount - 1);

    ~PreparedSound() => DisposeNative();
    internal void DisposeNative()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (NativeBuffer is IDisposable disposable) disposable.Dispose();
        GC.RemoveMemoryPressure(DecodedBytes);
        GC.SuppressFinalize(this);
    }
}
