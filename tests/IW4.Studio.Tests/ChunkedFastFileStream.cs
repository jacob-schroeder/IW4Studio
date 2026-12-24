namespace IW4.Studio.Tests;

internal sealed class ChunkedFastFileStream(byte[] bytes, bool seekable) : MemoryStream(bytes, writable: false)
{
    public override bool CanSeek => seekable;
    public int LargestRequest { get; private set; }

    public override int Read(Span<byte> buffer)
    {
        LargestRequest = Math.Max(LargestRequest, buffer.Length);
        return base.Read(buffer[..Math.Min(buffer.Length, 997)]);
    }
}
