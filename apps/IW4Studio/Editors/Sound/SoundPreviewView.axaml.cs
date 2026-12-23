using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IW4.Studio.Desktop.ViewModels;

namespace IW4.Studio.Desktop.Editors.Sound;

public sealed partial class SoundPreviewView : UserControl
{
    private bool _isImportInProgress;
    private bool _isExportInProgress;

    public SoundPreviewView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as SoundPreviewViewModel)?.RefreshReturningPreview();
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        (DataContext as SoundPreviewViewModel)?.PausePlayback();
        base.OnDetachedFromVisualTree(e);
    }

    private async void ImportButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_isImportInProgress ||
            DataContext is not SoundPreviewViewModel viewModel ||
            !viewModel.TryCaptureImportTarget(out SoundImportTarget? target) ||
            target is null)
        {
            return;
        }

        _isImportInProgress = true;
        try
        {
            IStorageFile? file = await AssetImportFile.PickSingleAsync(
                this,
                "Import MPEG Layer III audio",
                [
                    new FilePickerFileType("MP3 audio")
                    {
                        Patterns = ["*.mp3", "*.MP3"]
                    },
                    FilePickerFileTypes.All
                ]);
            if (file is null)
                return;

            byte[] sourceBytes;
            await using (Stream stream = await file.OpenReadAsync())
            {
                sourceBytes = await LoadedSoundImport.ReadMp3Async(stream);
            }

            SoundImportCandidate candidate = await Task.Run(() =>
                SoundImportCandidate.Compile(target, sourceBytes));
            _ = viewModel.TryStageImport(
                candidate,
                file.Name,
                out _);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            viewModel.ReportImportFailure(exception.Message);
        }
        finally
        {
            _isImportInProgress = false;
        }
    }

    private async void ExportButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_isExportInProgress ||
            DataContext is not SoundPreviewViewModel viewModel ||
            !viewModel.TryCaptureExport(out SoundExportPayload? export) ||
            export is null)
        {
            return;
        }

        _isExportInProgress = true;
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                viewModel.ReportExportFailure(
                    "The desktop file picker is unavailable.");
                return;
            }

            IStorageFile? destination = await storage.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export MPEG Layer III audio",
                    SuggestedFileName = SaveFilePickerName.WithoutDefaultExtension(
                        export.SuggestedFileName,
                        "mp3"),
                    DefaultExtension = "mp3",
                    ShowOverwritePrompt = true,
                    FileTypeChoices =
                    [
                        new FilePickerFileType("MP3 audio")
                        {
                            Patterns = ["*.mp3", "*.MP3"]
                        },
                        FilePickerFileTypes.All
                    ]
                });
            if (destination is null)
                return;

            await AssetExportFile.WriteAsync(destination, export.Bytes);

            viewModel.ReportExportSuccess(
                destination.TryGetLocalPath() ?? destination.Name);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is
                   IOException or
                   UnauthorizedAccessException or
                   NotSupportedException or
                   ArgumentException or
                   InvalidOperationException)
        {
            viewModel.ReportExportFailure(exception.Message);
        }
        finally
        {
            _isExportInProgress = false;
        }
    }

    private void ApplyButton_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as SoundPreviewViewModel)?.ApplyImportedPayload();

    private void RevertButton_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as SoundPreviewViewModel)?.RevertSound();
}
