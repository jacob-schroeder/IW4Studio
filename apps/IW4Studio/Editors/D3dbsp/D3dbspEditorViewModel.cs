using System.ComponentModel;
using IW4.Game.Assets.GfxMap;
using IW4.Formats.D3dbsp;
using IW4.Game.Zone;
using IW4.Studio.Desktop.ViewModels;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.D3dbsp;

public sealed record D3dbspGeneratedAssetTypeItem(string Name, string Role);

/// <summary>Desktop presentation and group import/export operations for one D3DBSP.</summary>
public sealed class D3dbspEditorViewModel
    : ObservableObject,
      IAssetEditorProperties,
      IAssetEditorDiagnostics, IDisposable
{
    private static readonly IReadOnlyList<D3dbspGeneratedAssetTypeItem>
        GeneratedAssetTypesValue = Array.AsReadOnly<D3dbspGeneratedAssetTypeItem>(
            D3dbspAssetTypeFacts.MultiplayerTypes
                .Select(assetType => new D3dbspGeneratedAssetTypeItem(
                    assetType.ToString(),
                    DescribeAssetType(assetType)))
                .ToArray());

    private readonly AssetEditorSession? _session;
    private readonly AssetEditorSurface _surface;
    private readonly string _assetName;
    private readonly bool _supportsFileRoundTrip;
    private readonly Func<string, Task>? _openInRadiant;
    private readonly Action? _openInLivePreview;
    private bool _isBusy;
    private CancellationTokenSource? _importing;
    private string _statusMessage;
    private IReadOnlyList<AssetValidationIssue> _diagnostics = [];

    public D3dbspEditorViewModel(
        AssetEditorSession session,
        Func<string, Task>? openInRadiant,
        Action? openInLivePreview)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _surface = session;
        if (!D3dbspAssetTypeFacts.IsMultiplayerType(session.Entry.AssetType) ||
            !D3dbspAssetTypeFacts.IsD3dbspName(session.Entry.OriginalName))
        {
            throw new InvalidDataException(
                "The D3DBSP view model can host only a multiplayer .d3dbsp asset group.");
        }

        _assetName = session.CaptureD3dbspGroup().AssetName;
        _supportsFileRoundTrip =
            D3dbspAssetTypeFacts.IsOwnedD3dbspName(_assetName);
        _openInRadiant = openInRadiant;
        _openInLivePreview = openInLivePreview;
        _statusMessage = _supportsFileRoundTrip
            ? string.Empty
            : "Import and export require an owned asset name ending in .d3dbsp.";
    }

    public D3dbspEditorViewModel(
        AssetEditorSurface surface,
        Func<string, Task>? openInRadiant,
        Action? openInLivePreview)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        _assetName = surface.Entry.OriginalName ??
            throw new InvalidDataException("Single-player map recovery requires an asset name.");
        _openInRadiant = openInRadiant;
        _openInLivePreview = openInLivePreview;
        _statusMessage = string.Empty;
    }

    public string AssetName => _assetName;
    public string FileName => Path.GetFileName(AssetName.Replace('\\', '/'));
    public string FileStem => Path.GetFileNameWithoutExtension(FileName);
    public string FileExtension => Path.GetExtension(FileName);

    public string SelectedAssetType => _surface.Entry.AssetType.ToString();

    public bool IsEditable => _session?.CanEdit ??
        _surface.Entry.Access == WorkspaceAssetAccess.Editable;

    public bool CanImport => _session is { IsDraftOpen: true } && IsEditable && !IsBusy && _supportsFileRoundTrip;
    public bool IsImporting => _importing is not null;

    public void CancelImport() => _importing?.Cancel();

    public void Dispose() => CancelImport();

    public bool CanExport => !IsBusy && _supportsFileRoundTrip;
    public bool ShowsFileActions => _session is not null;

    public bool ShowsOpenInRadiant => _openInRadiant is not null;
    public bool CanPreviewLoadedMap => _openInLivePreview is not null;

    internal void OpenInLivePreview()
    {
        if (!IsBusy) _openInLivePreview?.Invoke();
    }

    internal async Task OpenInRadiantAsync()
    {
        if (IsBusy || _openInRadiant is not { } open) return;

        IsBusy = true;
        try
        {
            await open(AssetName);
            SetDiagnostics([]);
            StatusMessage = "Started IW4 Radiant. Map recovery continues in its window.";
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            ReportFailure(exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;

            OnPropertyChanged(nameof(CanImport));
            OnPropertyChanged(nameof(CanExport));
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public IReadOnlyList<D3dbspGeneratedAssetTypeItem> GeneratedAssetTypes =>
        ShowsFileActions ? GeneratedAssetTypesValue : [];

    public string PropertySectionName => ShowsFileActions ? "D3DBSP group" : "Single-player map";

    public IReadOnlyList<AssetEditorProperty> EditorProperties =>
        ShowsFileActions ?
    [
        new("Wire name", AssetName),
        new("Selected asset type", SelectedAssetType),
        new("Group members", GeneratedAssetTypes.Count.ToString()),
        new("D3DBSP file I/O", _supportsFileRoundTrip ? "Available" : "Unavailable for this wire name"),
        new("Access", IsEditable ? "Editable" : "Read only")
    ] :
    [
        new("Wire name", AssetName),
        new("Selected asset type", SelectedAssetType),
        new("Access", IsEditable ? "Editable" : "Read only")
    ];

    public IReadOnlyList<AssetValidationIssue> Diagnostics => _diagnostics;

    public async Task<bool> ImportAsync(string path, string sourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        if (!CanImport || _session is not { } session)
            return false;

        using var operation = new CancellationTokenSource();
        _importing = operation;
        OnPropertyChanged(nameof(IsImporting));
        IsBusy = true;
        SetDiagnostics([]);
        StatusMessage = "Importing D3DBSP assets…";
        try
        {
            D3dbspWorkspaceAssetGroup current = session.CaptureD3dbspGroup();
            int fragmentProgramUploadCapacity = current.Assets
                .OfType<GfxWorldAsset>()
                .Single()
                .FragmentProgramUploadCapacity;
            D3dbspWorkspaceImportResult imported =
                await session.ImportD3dbspAsync(
                    path,
                    forceFullbright: false,
                    fragmentProgramUploadCapacity, operation.Token);
            StatusMessage =
                $"Imported {sourceName} as {imported.AssetName}. " +
                $"Replaced {imported.ReplacedRowCount} and added {imported.AddedRowCount} assets.";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Map import cancelled.";
            return false;
        }
        catch (Exception exception) when (exception is IOException or
                   UnauthorizedAccessException or InvalidDataException or
                   InvalidOperationException or NotSupportedException or
                   ArgumentException or OverflowException)
        {
            ReportFailure($"D3DBSP import failed: {exception.Message}");
            return false;
        }
        finally
        {
            _importing = null;
            OnPropertyChanged(nameof(IsImporting));
            IsBusy = false;
        }
    }

    public async Task<D3dbspFile?> CreateExportAsync()
    {
        if (!CanExport || _session is not { } session)
            return null;

        IsBusy = true;
        bool handedOffForWrite = false;
        SetDiagnostics([]);
        StatusMessage = "Preparing the D3DBSP export…";
        try
        {
            D3dbspFile file = await Task.Run(
                session.CreateD3dbspFile);
            StatusMessage = "D3DBSP is ready to export.";
            handedOffForWrite = true;
            return file;
        }
        catch (Exception exception) when (exception is InvalidDataException or
                   InvalidOperationException or NotSupportedException or
                   ArgumentException or OverflowException)
        {
            ReportFailure($"D3DBSP export failed: {exception.Message}");
            return null;
        }
        finally
        {
            if (!handedOffForWrite)
                IsBusy = false;
        }
    }

    public void ReportExportSuccess(string destinationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationName);
        IsBusy = false;
        SetDiagnostics([]);
        StatusMessage = $"Exported D3DBSP to {destinationName}.";
    }

    public void ReportExportCancelled()
    {
        IsBusy = false;
        SetDiagnostics([]);
        StatusMessage = "D3DBSP export cancelled; no file was written.";
    }

    public void ReportFailure(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        IsBusy = false;
        StatusMessage = message;
        SetDiagnostics(
        [
            new AssetValidationIssue(
                "d3dbsp",
                message,
                AssetValidationSeverity.Error)
        ]);
    }

    private void SetDiagnostics(IReadOnlyList<AssetValidationIssue> diagnostics)
    {
        _diagnostics = diagnostics;
        OnPropertyChanged(nameof(Diagnostics));
    }

    private static string DescribeAssetType(XAssetType assetType) => assetType switch
    {
        XAssetType.ColMapMp => "Collision geometry and spatial queries",
        XAssetType.ComMap => "Primary lights and shared world data",
        XAssetType.GameMapMp => "Multiplayer game-world data",
        XAssetType.MapEnts => "Entity text and map stages",
        XAssetType.FxMap => "Map effects and glass-world data",
        XAssetType.GfxMap => "Renderable world geometry and lighting",
        _ => throw new ArgumentOutOfRangeException(nameof(assetType))
    };
}
