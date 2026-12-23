using System.Collections.ObjectModel;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Workbench.Tools.ConsoleOutput;

/// <summary>
/// Bounded, observable activity history for the Studio workbench console.
/// Producers write explicitly; this type never redirects process output.
/// </summary>
public sealed class ConsoleOutputBuffer : ObservableObject
{
    private const int Capacity = 1_000;
    private readonly ObservableCollection<ConsoleOutputEntry> _entries = new();

    public ConsoleOutputBuffer()
    {
        Entries = new ReadOnlyObservableCollection<ConsoleOutputEntry>(_entries);
    }

    public ReadOnlyObservableCollection<ConsoleOutputEntry> Entries { get; }

    public bool HasEntries => _entries.Count != 0;

    public void Append(ConsoleOutputLevel level, string source, string message)
    {
        var entry = new ConsoleOutputEntry(DateTimeOffset.UtcNow, level, source, message);
        bool hadEntries = HasEntries;
        if (_entries.Count == Capacity)
            _entries.RemoveAt(0);

        _entries.Add(entry);
        if (!hadEntries)
            OnPropertyChanged(nameof(HasEntries));
    }
}
