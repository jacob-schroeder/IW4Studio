using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IW4.Radiant.Desktop.Editing;

namespace IW4.Radiant.Desktop.Views;

public partial class MainWindow
{
    private void NavigationPoint_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        FinishGestures();
        BeginPlacement("navigation point", (position, _) =>
        {
            NavigationEditing.Place(_session, position);
            Inspector.ShowEntity();
        });
    }

    private async void ExportNavigation_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs.BlocksInput) return;
        FinishGestures();
        string script;
        try { script = NavigationEditing.Export(_session.Document); }
        catch (ArgumentException exception)
        {
            await _dialogs.MessageAsync("Cannot export navigation", exception.Message);
            return;
        }
        var file = await _dialogs.ShowModalAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export navigation GSC",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_session.FilePath ?? "mp_custom.map") + ".gsc",
            DefaultExtension = "gsc", ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("GSC source") { Patterns = ["*.gsc"] }]
        }));
        if (file is null) return;
        try
        {
            string path = file.TryGetLocalPath() ?? throw new NotSupportedException("Choose a local file for navigation GSC.");
            await File.WriteAllTextAsync(path, script);
            SetStatus($"Exported navigation GSC - {Path.GetFileName(path)}");
        }
        catch (Exception exception) when (FileOperationErrors.IsExpected(exception))
        {
            await _dialogs.MessageAsync("Cannot export navigation", exception.Message);
        }
    }
}
