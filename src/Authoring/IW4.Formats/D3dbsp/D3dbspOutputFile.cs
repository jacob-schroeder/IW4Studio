namespace IW4.Formats.D3dbsp;

/// <summary>Publishes a completed map or package from an adjacent, flushed file.</summary>
public static class D3dbspOutputFile
{
    public static void WriteNew(string path, ReadOnlyMemory<byte> bytes) =>
        Write(path, overwrite: false, stream => stream.Write(bytes.Span));

    public static void WriteNew(string path, Action<Stream> write) =>
        Write(path, overwrite: false, write);

    internal static void Write(string path, bool overwrite, Action<Stream> write)
    {
        string outputPath = Path.GetFullPath(path);
        if (!overwrite && File.Exists(outputPath))
            throw new IOException($"Output file '{outputPath}' already exists.");

        string directory = Path.GetDirectoryName(outputPath) ??
            throw new InvalidDataException("The output path has no containing directory.");
        string temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 1024 * 1024,
            FileOptions.SequentialScan);
        try
        {
            using (stream)
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, outputPath, overwrite);
        }
        catch (Exception failure)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                failure.Data["TemporaryFileCleanup"] = cleanup;
            }
            throw;
        }
    }
}
