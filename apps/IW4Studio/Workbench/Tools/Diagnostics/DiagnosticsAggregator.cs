using System.Collections.ObjectModel;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Workbench.Tools.Diagnostics;

/// <summary>
/// Aggregates independently replaceable diagnostic snapshots into one
/// observable workbench projection.
/// </summary>
public sealed class DiagnosticsAggregator : ObservableObject, IDisposable
{
    private readonly Dictionary<string, WorkbenchDiagnostic[]> _diagnosticsBySource =
        new(StringComparer.Ordinal);
    private readonly List<string> _sourceOrder = new();
    private readonly ObservableCollection<WorkbenchDiagnostic> _entries = new();
    private bool _disposed;

    public DiagnosticsAggregator()
    {
        Entries = new ReadOnlyObservableCollection<WorkbenchDiagnostic>(_entries);
    }

    public ReadOnlyObservableCollection<WorkbenchDiagnostic> Entries { get; }

    public bool HasEntries => _entries.Count != 0;

    /// <summary>
    /// Atomically replaces every diagnostic owned by <paramref name="source"/>.
    /// Entry keys must be unique within that source.
    /// </summary>
    public void ReplaceBySource(
        string source,
        IEnumerable<WorkbenchDiagnostic> diagnostics,
        bool insertFirst = false)
    {
        ThrowIfDisposed();
        WorkbenchDiagnostic[] snapshot = ValidateSnapshot(source, diagnostics);
        if (!_diagnosticsBySource.TryGetValue(source, out var current))
            _sourceOrder.Insert(insertFirst ? 0 : _sourceOrder.Count, source);
        else if (current.SequenceEqual(snapshot))
            return;

        _diagnosticsBySource[source] = snapshot;
        ReconcileProjection();
    }

    public void ClearSource(string source)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        if (!_diagnosticsBySource.Remove(source))
            return;

        _sourceOrder.Remove(source);
        ReconcileProjection();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _diagnosticsBySource.Clear();
        _sourceOrder.Clear();
        ReconcileProjection();
    }

    private static WorkbenchDiagnostic[] ValidateSnapshot(
        string source,
        IEnumerable<WorkbenchDiagnostic> diagnostics)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(diagnostics);

        WorkbenchDiagnostic[] snapshot = diagnostics.ToArray();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkbenchDiagnostic? diagnostic in snapshot)
        {
            if (diagnostic is null)
                throw new ArgumentException("A diagnostic snapshot cannot contain null.", nameof(diagnostics));

            if (!string.Equals(source, diagnostic.Source, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Diagnostic source '{diagnostic.Source}' does not match snapshot source '{source}'.",
                    nameof(diagnostics));
            }

            if (!keys.Add(diagnostic.Key))
            {
                throw new ArgumentException(
                    $"Diagnostic key '{diagnostic.Key}' is duplicated for source '{source}'.",
                    nameof(diagnostics));
            }
        }

        return snapshot;
    }

    private void ReconcileProjection()
    {
        bool hadEntries = HasEntries;
        WorkbenchDiagnostic[] desired = _sourceOrder
            .SelectMany(source => _diagnosticsBySource[source])
            .ToArray();

        for (int desiredIndex = 0; desiredIndex < desired.Length; desiredIndex++)
        {
            WorkbenchDiagnostic next = desired[desiredIndex];
            if (desiredIndex < _entries.Count &&
                HasSameIdentity(_entries[desiredIndex], next))
            {
                if (_entries[desiredIndex] != next)
                    _entries[desiredIndex] = next;

                continue;
            }

            int existingIndex = FindIdentity(next, desiredIndex + 1);
            if (existingIndex >= 0)
            {
                _entries.Move(existingIndex, desiredIndex);
                if (_entries[desiredIndex] != next)
                    _entries[desiredIndex] = next;
            }
            else
            {
                _entries.Insert(desiredIndex, next);
            }
        }

        while (_entries.Count > desired.Length)
            _entries.RemoveAt(_entries.Count - 1);

        if (hadEntries != HasEntries)
            OnPropertyChanged(nameof(HasEntries));
    }

    private int FindIdentity(WorkbenchDiagnostic target, int startIndex)
    {
        for (int index = startIndex; index < _entries.Count; index++)
        {
            if (HasSameIdentity(_entries[index], target))
                return index;
        }

        return -1;
    }

    private static bool HasSameIdentity(
        WorkbenchDiagnostic left,
        WorkbenchDiagnostic right) =>
        string.Equals(left.Source, right.Source, StringComparison.Ordinal) &&
        string.Equals(left.Key, right.Key, StringComparison.Ordinal);

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(_disposed, this);
}
