namespace IW4.Game.Assets;

// A loaded byte range can be shared until a caller needs a mutable array.
// Authored arrays already belong to the caller and retain their original identity.
internal struct AssetByteBuffer
{
    private readonly ReadOnlyMemory<byte>? _source;
    private byte[]? _writable;

    internal AssetByteBuffer(ReadOnlyMemory<byte>? source) => _source = source;
    internal AssetByteBuffer(byte[]? bytes) => _writable = bytes;

    internal ReadOnlyMemory<byte>? Memory =>
        Volatile.Read(ref _writable) is { } bytes ? bytes : _source;

    internal ReadOnlyMemory<byte>? Snapshot() =>
        Volatile.Read(ref _writable) is { } bytes ? bytes.ToArray() : _source;

    internal byte[]? GetWritableBytes()
    {
        var current = Volatile.Read(ref _writable);
        if (current != null || _source is not { } source) return current;
        var copy = source.ToArray();
        return Interlocked.CompareExchange(ref _writable, copy, null) ?? copy;
    }
}
