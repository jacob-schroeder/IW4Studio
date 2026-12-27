using IW4.Game.Zone;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Desktop.Workbench.Tools.Diagnostics;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Workbench.Tools.MemoryBudget;

public sealed class MemoryBudgetViewModel : ObservableObject, IDisposable
{
    private readonly FastFileEditingSession _session;
    private readonly DiagnosticsAggregator _diagnostics;
    private readonly Action<XAssetType, string> _openAsset;
    private MemoryAssetList? _assets;
    private CancellationTokenSource? _measurement;
    private Task _pending = Task.CompletedTask;
    private long _requestedRevision = -1;
    private bool _showDiagnostics;
    private bool _hasDrafts;

    internal MemoryBudgetViewModel(FastFileEditingSession session, DiagnosticsAggregator diagnostics,
        Action<XAssetType, string> openAsset, Action revealDiagnostics)
    {
        _session = session;
        _diagnostics = diagnostics;
        _openAsset = openAsset;
        RetryCommand = new ViewModelCommand(() => Refresh(force: true));
        ShowDiagnosticsCommand = new ViewModelCommand(() =>
        {
            _showDiagnostics = true;
            PublishDiagnostics();
            revealDiagnostics();
        });
    }

    public ViewModelCommand RetryCommand { get; }
    public ViewModelCommand ShowDiagnosticsCommand { get; }
    public MemoryBudgetReport? Report { get; private set; }
    public string? Error { get; private set; }
    public bool HasReport => Report is not null;
    public bool HasError => Error is not null;
    public string Status => HasError ? "Memory unavailable" : "Measuring memory";
    public string ToolTip => Report is { } report
        ? $"Memory Budget - applied revision {report.Revision:N0}\n{report.Scope}\n" +
          $"{report.Main.Name} - {report.Main.Margin}\n{report.Local.Name} - {report.Local.Margin}\n{report.Limits}" +
          (HasDrafts ? "\nUnapplied changes excluded." : "")
        : Error ?? Status;
    public bool HasDrafts
    {
        get => _hasDrafts;
        internal set
        {
            if (!SetProperty(ref _hasDrafts, value)) return;
            OnPropertyChanged(nameof(ToolTip));
            PublishDiagnostics();
        }
    }

    public MemoryAssetList Assets => _assets ??= new(Report?.Assets ?? []);

    internal void OpenAsset(MemoryBudgetRow row)
    {
        if (row.Root is { Asset: { } asset } root && Report?.Revision == _session.Revision)
            _openAsset(root.SerializedType, asset.NormalizedName);
    }

    internal void Refresh(bool force = false)
    {
        long revision = _session.Revision;
        if (!force && revision == _requestedRevision) return;
        _requestedRevision = revision;
        _measurement?.Cancel();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_session.CancellationToken);
        _measurement = request;
        SetResult(null, null);
        _pending = MeasureAsync(_pending, request, revision);
    }

    private async Task MeasureAsync(Task previous, CancellationTokenSource request, long revision)
    {
        using (request)
        {
            CancellationToken token = request.Token;
            MemoryBudgetReport? report = null;
            string? error = null;
            try
            {
                // Only one link per workspace at a time, even across bursts of applied edits.
                await previous;
                if (revision != 0) await Task.Delay(300, token);
                report = await Task.Run(() =>
                {
                    var memory = _session.CaptureAppliedZoneMemory(token);
                    token.ThrowIfCancellationRequested();
                    return new MemoryBudgetReport(_session.Workspace, memory, revision);
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or InvalidOperationException or NotSupportedException or ArgumentException or KeyNotFoundException or OverflowException)
            {
                error = $"Could not measure applied revision {revision:N0}. {ex.Message}";
            }

            if (token.IsCancellationRequested) return;
            _measurement = null;
            if (revision == _session.Revision) SetResult(report, error);
            else Refresh();
        }
    }

    private void SetResult(MemoryBudgetReport? report, string? error)
    {
        Report = report;
        Error = error;
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ToolTip));
        _assets?.SetAssets(report?.Assets ?? []);
        PublishDiagnostics();
    }

    private void PublishDiagnostics()
    {
        if (_showDiagnostics)
            _diagnostics.ReplaceBySource(MemoryBudgetDiagnostics.Source,
                MemoryBudgetDiagnostics.Describe(Report, HasDrafts, Error), insertFirst: true);
    }

    public void Dispose()
    {
        _measurement?.Cancel();
        _measurement = null;
    }
}
