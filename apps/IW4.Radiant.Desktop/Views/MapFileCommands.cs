using Avalonia.Controls;
using Avalonia.Platform.Storage;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.MapSource.Recovery;
using IW4.Radiant.Desktop.Rendering;

namespace IW4.Radiant.Desktop.Views;

internal sealed class MapFileCommands
{
    private readonly Window _owner;
    private readonly EditorSession _session;
    private readonly EditorDialogs _dialogs;
    private readonly Action _finishGestures;
    private readonly Action _frameLoadedMap;
    private readonly Func<string, Task> _loadRecoveredAssets;
    private readonly Action<string> _setStatus;
    private readonly Action _clearLeakPath;
    private bool _allowClose, _closePromptOpen;

    internal MapFileCommands(Window owner, EditorSession session, EditorDialogs dialogs,
        Action finishGestures, Action frameLoadedMap, Action<string> setStatus, Action clearLeakPath,
        Func<string, Task> loadRecoveredAssets)
    {
        _owner = owner;
        _session = session;
        _dialogs = dialogs;
        _finishGestures = finishGestures;
        _frameLoadedMap = frameLoadedMap;
        _loadRecoveredAssets = loadRecoveredAssets;
        _setStatus = setStatus;
        _clearLeakPath = clearLeakPath;
        owner.Closing += OnClosing;
    }

    internal async Task NewAsync()
    {
        if (_dialogs.BlocksInput || !await ConfirmDiscardAsync()) return;
        _session.Replace(MapDocument.Create(), null);
        _clearLeakPath();
        _frameLoadedMap();
    }
    internal async Task OpenAsync()
    {
        if (_dialogs.BlocksInput || !await ConfirmDiscardAsync()) return;
        var files = await _dialogs.ShowModalAsync(() => _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Radiant source map", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Radiant source") { Patterns = ["*.map"] }]
        }));
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await LoadAsync(path);
    }

    internal async Task OpenPathAsync(string path)
    {
        if (_dialogs.BlocksInput || !await ConfirmDiscardAsync()) return;
        await LoadAsync(path);
    }

    internal async Task RecoverAsync(string input, string group)
    {
        if (_dialogs.BlocksInput || !await ConfirmDiscardAsync()) return;
        var warnings = new List<string>();
        string path, project;
        MapDocument document;
        try
        {
            _dialogs.SetBusy(true);
            _setStatus($"Recovering editable map from {Path.GetFileName(input)}");
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents))
                throw new DirectoryNotFoundException("The Documents folder is unavailable.");
            project = Path.Combine(documents, "IW4 Radiant", "Recovered",
                $"{Path.GetFileNameWithoutExtension(input)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
            (path, document) = await Task.Run(() => MapSourceRecovery.Recover(input, project, group, warnings.Add));
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            _dialogs.SetBusy(false);
            await _dialogs.MessageAsync("Cannot recover map", exception.Message);
            return;
        }
        finally { _dialogs.SetBusy(false); }

        await LoadAsync(path, Path.Combine(project, "raw"), warnings, document);
    }

    private async Task LoadAsync(string path, string? raw = null, List<string>? warnings = null,
        MapDocument? document = null)
    {
        try
        {
            _dialogs.SetBusy(true);
            var project = MapSourceRecovery.FindProject(path);
            raw ??= project?.Raw;
            _setStatus($"Loading {Path.GetFileName(path)}");
            var skippedFaceLines = new List<int>();
            document ??= await Task.Run(() => MapFile.Read(path, skippedFaceLines));
            RecoveredMapLighting? lighting = null;
            string? lightingIssue = null;
            if (project is { } recovery)
            {
                try { lighting = await Task.Run(() => RecoveredMapLighting.Read(recovery.Bsp)); }
                catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
                {
                    lightingIssue = $" Could not load recovered lighting. {exception.Message}";
                }
            }
            if (raw is not null) await _loadRecoveredAssets(raw);
            _session.Replace(document, path, recovered: raw is not null, lighting: lighting);
            _clearLeakPath();
            _frameLoadedMap();
            int preserved = document.Entities.Sum(entity => entity.PreservedPrimitives.Count);
            string status = warnings is null ? $"Opened {Path.GetFileName(path)}." : $"Recovered {path}.";
            if (warnings is { Count: > 0 }) status += $" Recovery warnings ({warnings.Count}) - {warnings[0]}";
            if (skippedFaceLines.Count == 1)
                status += $" Skipped a degenerate brush face on line {skippedFaceLines[0]}.";
            else if (skippedFaceLines.Count > 1)
                status += $" Skipped {skippedFaceLines.Count} degenerate brush faces, starting on line {skippedFaceLines[0]}.";
            if (preserved > 0)
                status += $" {preserved} unsupported primitives are preserved on save and are not displayed.";
            _setStatus(status + lightingIssue);
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception)) { _dialogs.SetBusy(false); await _dialogs.MessageAsync("Cannot open map", exception.Message); }
        finally { _dialogs.SetBusy(false); }
    }
    internal async Task<bool> SaveAsync(bool saveAs)
    {
        if (_dialogs.BlocksInput) return false;
        _finishGestures();
        string? path = saveAs ? null : _session.FilePath;
        if (path is null)
        {
            var file = await _dialogs.ShowModalAsync(() => _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Radiant source map", SuggestedFileName = Path.GetFileNameWithoutExtension(_session.FilePath ?? "untitled.map"),
                DefaultExtension = "map", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("Radiant source") { Patterns = ["*.map"] }]
            }));
            path = file?.TryGetLocalPath();
            if (path is null) return false;
        }
        try
        {
            _dialogs.SetBusy(true);
            _session.Prefabs.ValidateMapSave(_session.Document, _session.FilePath, path);
            await Task.Run(() => MapFile.Write(_session.Document, path));
            _session.MarkSaved(path);
            _setStatus($"Saved {Path.GetFileName(path)}.");
            return true;
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            _dialogs.SetBusy(false);
            await _dialogs.MessageAsync("Cannot save map", exception.Message);
            return false;
        }
        finally { _dialogs.SetBusy(false); }
    }
    private async Task<bool> ConfirmDiscardAsync()
    {
        _finishGestures();
        if (!_session.IsDirty) return true;
        string? choice = await _dialogs.ChoiceAsync("Unsaved map", "Save your changes before continuing?", ["Save", "Discard", "Cancel"]);
        return choice == "Discard" || choice == "Save" && await SaveAsync(false);
    }
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        if (_dialogs.BlocksInput) { e.Cancel = true; return; }
        _finishGestures();
        if (!_session.IsDirty) return;
        e.Cancel = true;
        if (_closePromptOpen) return;
        _closePromptOpen = true;
        try
        {
            if (await ConfirmDiscardAsync()) { _allowClose = true; _owner.Close(); }
        }
        finally { _closePromptOpen = false; }
    }
}
