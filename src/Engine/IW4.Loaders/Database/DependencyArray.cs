using System.Collections;
using IW4.Game.IO;

namespace IW4.Loaders.Database;

// Pure, fixed-width rows only. Pointer fixups and script-string resolution must
// still run in stream order while the zone is being registered.
internal sealed class DependencyArray<T> : IReadOnlyList<T>
{
    private readonly DependencyPayload payload;
    private readonly Func<FastFileCursor, T> read;
    private readonly Lock gate = new();
    private WeakReference<T[]>? cached;

    private DependencyArray(DependencyPayload payload, int count, Func<FastFileCursor, T> read) =>
        (this.payload, Count, this.read) = (payload, count, read);

    internal static IReadOnlyList<T> Read(ReadOnlyMemory<byte> bytes, int count, Func<FastFileCursor, T> read) =>
        DependencyPayload.From(bytes) is { } payload
            ? new DependencyArray<T>(payload, count, read) : Decode(bytes, count, read);

    private static T[] Decode(ReadOnlyMemory<byte> bytes, int count, Func<FastFileCursor, T> read)
    {
        var rows = new T[count];
        var cursor = new FastFileCursor(bytes);
        for (int i = 0; i < rows.Length; i++) rows[i] = read(cursor);
        return rows;
    }

    public int Count { get; }
    public T this[int index] => Values()[index];
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Values()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private T[] Values()
    {
        if (Volatile.Read(ref cached) is { } last && last.TryGetTarget(out var rows)) return rows;
        lock (gate)
        {
            if (cached != null && cached.TryGetTarget(out rows)) return rows;
            rows = Decode(payload.GetBytes(), Count, read);
            Volatile.Write(ref cached, new(rows));
            return rows;
        }
    }
}
