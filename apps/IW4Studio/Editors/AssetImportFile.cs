using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace IW4.Studio.Desktop.Editors;

internal static class AssetImportFile
{
    internal static async Task<IStorageFile?> PickSingleAsync(
        Control view,
        string title,
        IReadOnlyList<FilePickerFileType> fileTypes)
    {
        IStorageProvider storage = TopLevel.GetTopLevel(view)?.StorageProvider ??
            throw new InvalidOperationException(
                "The desktop file picker is unavailable.");

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = fileTypes
            });
        return files.FirstOrDefault();
    }

    internal static async Task<byte[]> ReadBytesAsync(IStorageFile file)
    {
        await using Stream stream = await file.OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }
}
