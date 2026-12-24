using System.Buffers;
using System.Collections;
using System.Runtime.InteropServices;

namespace IW4.Loaders.Database;

// Creating and slicing memory must not read the file. Only a span, pin or list read
// needs the bytes. The array can be collected once the reader has finished with it.
internal sealed class DependencyPayload(DependencyPayloadSource source, int offset, int length)
    : MemoryManager<byte>, IReadOnlyList<byte>
{
    private readonly Lock gate = new();
    private WeakReference<byte[]>? cached;

    public override Memory<byte> Memory => CreateMemory(length);
    public int Count => length;
    public byte this[int index] => GetBytes()[index];
    public IEnumerator<byte> GetEnumerator() => ((IEnumerable<byte>)GetBytes()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override Span<byte> GetSpan() => GetBytes();
    public override MemoryHandle Pin(int elementIndex = 0) => GetBytes().AsMemory(elementIndex).Pin();
    public override void Unpin() { } // The returned array handle owns its pin.
    protected override void Dispose(bool disposing) { } // The session owns the file.

    internal static DependencyPayload? From(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetMemoryManager<byte, DependencyPayload>(bytes, out var payload, out int start, out int count)
        && start == 0 && count == payload.Count ? payload : null;

    internal byte[] GetBytes()
    {
        if (Volatile.Read(ref cached) is { } last && last.TryGetTarget(out var bytes)) return bytes;
        lock (gate)
        {
            if (cached != null && cached.TryGetTarget(out bytes)) return bytes;
            bytes = source.Read(offset, length);
            Volatile.Write(ref cached, new(bytes));
            return bytes;
        }
    }
}
