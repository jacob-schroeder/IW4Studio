using System.Collections.ObjectModel;

namespace IW4.Studio.Documents.MenuEditing;

// Snapshot records delegate equality to each list. Keep the copied values
// immutable so separately projected menus compare and hash by their contents.
internal sealed class MenuValueList<T>(IEnumerable<T> values)
    : ReadOnlyCollection<T>(values.ToArray())
{
    public override bool Equals(object? obj) =>
        ReferenceEquals(this, obj) ||
        obj is MenuValueList<T> other && this.SequenceEqual(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (T value in this)
            hash.Add(value);
        return hash.ToHashCode();
    }
}
