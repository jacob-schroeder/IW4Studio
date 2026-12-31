using System.IO.Compression;
using System.Security.Cryptography;

namespace IW4.Radiant.Desktop.Compilation;

internal sealed class Cod4BuildImageCache : IDisposable
{
    private const int MaximumImageBytes = 256 * 1024 * 1024;
    private const int MaximumCachedBytes = MaximumImageBytes;
    private readonly Dictionary<string, ZipArchive> _archives = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ImagePath, string? IwdPath), (byte[] Bytes, string Digest)> _images = [];
    private readonly Queue<(string ImagePath, string? IwdPath)> _readOrder = new();
    private int _cachedBytes;

    internal (byte[] Bytes, string Digest) Read(string imagePath, string? iwdPath)
    {
        var key = (imagePath, iwdPath);
        if (_images.TryGetValue(key, out var image)) return image;

        byte[] bytes = ReadImage(imagePath, iwdPath);
        image = (bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        while (_cachedBytes + bytes.Length > MaximumCachedBytes)
        {
            _images.Remove(_readOrder.Dequeue(), out var oldest);
            _cachedBytes -= oldest.Bytes.Length;
        }
        _images.Add(key, image);
        _readOrder.Enqueue(key);
        _cachedBytes += bytes.Length;
        return image;
    }

    private byte[] ReadImage(string imagePath, string? iwdPath)
    {
        if (iwdPath is null)
        {
            using var stream = File.OpenRead(imagePath);
            return ReadBytes(stream, stream.Length);
        }
        if (!_archives.TryGetValue(iwdPath, out var archive))
            _archives.Add(iwdPath, archive = ZipFile.OpenRead(iwdPath));
        var entry = archive.GetEntry(imagePath) ??
            throw new FileNotFoundException($"Missing image '{imagePath}' in '{iwdPath}'.");
        using var content = entry.Open();
        return ReadBytes(content, entry.Length);

        byte[] ReadBytes(Stream stream, long length)
        {
            if (length > MaximumImageBytes)
                throw new NotSupportedException($"Image '{imagePath}' exceeds the 256 MiB import limit.");
            var bytes = new byte[checked((int)length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }

    public void Dispose()
    {
        foreach (ZipArchive archive in _archives.Values) archive.Dispose();
    }
}
