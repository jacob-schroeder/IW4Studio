namespace IW4.Loaders.IO;

public sealed class SysFileSystem
{
    public SysFileHandle Sys_OpenFile(string path, FileShare share = FileShare.Read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            share,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
        try
        {
            return new SysFileHandle(stream, startOffset: 0);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public SysFileHandle Sys_OpenFile(Stream handle, int startOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (!handle.CanRead)
            throw new ArgumentException("The system-file handle must be readable.", nameof(handle));
        if (startOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(startOffset));
        if (handle.CanSeek && startOffset > handle.Length)
            throw new ArgumentOutOfRangeException(nameof(startOffset), "The system-file start offset is beyond the handle length.");
        if (!handle.CanSeek && startOffset != 0)
        {
            throw new ArgumentException(
                "A non-seekable SysFile cannot represent a non-zero start offset.",
                nameof(handle));
        }

        if (handle.CanSeek)
            handle.Position = startOffset;

        return new SysFileHandle(handle, startOffset);
    }
}
