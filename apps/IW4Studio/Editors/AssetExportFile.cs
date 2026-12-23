using System.Text;
using Avalonia.Platform.Storage;

namespace IW4.Studio.Desktop.Editors;

internal static class AssetExportFile
{
    internal static Task WriteAsync(
        IStorageFile destination,
        ReadOnlyMemory<byte> bytes) =>
        WriteAsync(destination, stream => stream.WriteAsync(bytes));

    internal static Task WriteTextAsync(IStorageFile destination, string text) =>
        WriteAsync(destination, async stream =>
        {
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteAsync(text);
        });

    private static async Task WriteAsync(IStorageFile destination, Func<Stream, ValueTask> write)
    {
        string? localPath = destination.TryGetLocalPath();
        if (localPath is not null)
        {
            string directory = Path.GetDirectoryName(localPath) ??
                throw new IOException(
                    "The selected destination has no parent directory.");
            string temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(localPath)}.{Guid.NewGuid():N}.tmp");
            var temporary = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true);
            try
            {
                await using (temporary)
                    await write(temporary);
                File.Move(temporaryPath, localPath, overwrite: true);
            }
            catch
            {
                File.Delete(temporaryPath);
                throw;
            }
            return;
        }

        await using Stream stream = await destination.OpenWriteAsync();
        if (!stream.CanSeek)
        {
            throw new NotSupportedException(
                "The selected storage destination does not support a safe replacement write.");
        }
        stream.SetLength(0);
        stream.Position = 0;
        await write(stream);
        await stream.FlushAsync();
    }
}
