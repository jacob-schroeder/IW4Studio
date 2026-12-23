using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Desktop.Workbench.Selection;
using IW4.Studio.Documents;
using Material.Icons;

namespace IW4.Studio.Desktop.Workbench.Tools;

public abstract class StreamedAssetBrowser<TEntry> : ObservableObject, IStreamedAssetBrowser, IDisposable
    where TEntry : class, IStreamedAssetEntry
{
    private readonly IWorkbenchSelectionContext _selection;
    private readonly WorkbenchAssetSelectionSource _source;
    private readonly string _label;
    private readonly CancellationTokenSource _lifetime = new();
    private FastFileWorkspace? _workspace;
    private IReadOnlyList<TEntry> _entries = [];
    private IReadOnlyList<TEntry> _visibleEntries = [];
    private TEntry? _selectedEntry;
    private string _searchText = string.Empty;
    private string? _failure;
    private bool _loading;

    private protected StreamedAssetBrowser(FastFileWorkspace workspace, IWorkbenchSelectionContext selection,
        WorkbenchAssetSelectionSource source, string label)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _source = source;
        _label = label;
        _selection.SelectionChanged += SelectionChanged;
        RetryCommand = new ViewModelCommand(() => _ = EnsureCapturedAsync());
    }

    IReadOnlyList<IStreamedAssetEntry> IStreamedAssetBrowser.VisibleEntries => VisibleEntries;
    IStreamedAssetEntry? IStreamedAssetBrowser.SelectedEntry
    {
        get => SelectedEntry;
        set => SelectedEntry = (TEntry?)value;
    }

    public abstract MaterialIconKind EmptyIcon { get; }
    public string EmptyMessage => $"No {_label} found";
    public ViewModelCommand RetryCommand { get; }
    public string SearchPlaceholderText => $"Search {_label}";
    public bool HasError => _failure is not null;
    public bool IsEmpty => _workspace is null && VisibleEntries.Count == 0;
    public string ResultText => _failure ?? (_loading ? $"Loading {_label}…"
        : string.IsNullOrWhiteSpace(SearchText) ? $"{_entries.Count:N0} {_label}"
        : $"{VisibleEntries.Count:N0} of {_entries.Count:N0}");

    public IReadOnlyList<TEntry> VisibleEntries
    {
        get => _visibleEntries;
        private set => SetProperty(ref _visibleEntries, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
                RebuildProjection();
        }
    }

    public TEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value) && value is not null)
                _selection.Select(value.ToSelection());
        }
    }

    internal async Task EnsureCapturedAsync()
    {
        if (_workspace is not { } workspace || _loading) return;
        _loading = true;
        _failure = null;
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ResultText));
        CancellationToken token = _lifetime.Token;
        try
        {
            var entries = await Task.Run(() => CaptureEntries(workspace, token), token);
            if (token.IsCancellationRequested) return;
            _entries = entries;
            _workspace = null;
            RebuildProjection();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failure = $"Could not load {_label}. {exception.Message}";
        }
        finally
        {
            _loading = false;
            if (!token.IsCancellationRequested)
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ResultText));
            }
        }
    }

    private protected abstract IReadOnlyList<TEntry> CaptureEntries(FastFileWorkspace workspace, CancellationToken token);
    private protected abstract bool Matches(TEntry entry, string query);

    internal TEntry RequireEntry(WorkbenchAssetSelectionIdentity identity) =>
        FindEntry(identity) ?? throw new KeyNotFoundException("The streamed asset is not part of this workspace.");

    private TEntry? FindEntry(WorkbenchAssetSelectionIdentity? identity)
    {
        if (identity is not { } key || key.Source != _source) return null;
        // Each browser assigns contiguous ordinals in capture order. Retain the document check.
        int? ordinal = key.StreamedImageIdentity?.Ordinal ?? key.StreamedSoundIdentity?.Ordinal;
        if (ordinal is not int index || (uint)index >= (uint)_entries.Count) return null;
        TEntry entry = _entries[index];
        return entry.ToSelection().Identity == key ? entry : null;
    }

    private void RebuildProjection()
    {
        string query = SearchText.Trim();
        IReadOnlyList<TEntry> visible = query.Length == 0 ? _entries
            : Array.AsReadOnly(_entries.Where(entry => Matches(entry, query)).ToArray());
        bool hidden = SelectedEntry is not null && !visible.Contains(SelectedEntry);
        VisibleEntries = visible;
        if (hidden) _selection.Clear(_source);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ResultText));
    }

    private void SelectionChanged(object? sender, WorkbenchSelectionChangedEventArgs args) =>
        SetProperty(ref _selectedEntry, FindEntry(args.Current?.Identity), nameof(SelectedEntry));

    public void Dispose()
    {
        if (_lifetime.IsCancellationRequested) return;
        _selection.SelectionChanged -= SelectionChanged;
        _workspace = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
