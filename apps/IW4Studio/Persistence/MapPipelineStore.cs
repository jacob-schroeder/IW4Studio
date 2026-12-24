using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IW4.Render;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Views;

namespace IW4.Studio.Desktop.Persistence;

internal static class MapPipelineStore
{
    private const int MaxArchiveSize = 96 * 1024 * 1024;
    private const int DiskBudget = 256 * 1024 * 1024;
    private const string Extension = ".iw4pipelines";
    private static readonly Lock Gate = new();
    private static int _generation;

    internal static int Generation => Volatile.Read(ref _generation);

    private static string DirectoryPath => StudioLocalData.GetDirectory("RenderCache");

    private static string CachePath(string sourcePath)
    {
        byte[] name = SHA256.HashData(Encoding.UTF8.GetBytes(sourcePath));
        return Path.Combine(DirectoryPath, Convert.ToHexString(name) + Extension);
    }

    // A build or file replacement invalidates the prediction. Changes in linked
    // assets are handled by matching each live draw against the complete source.
    private static byte[] Checksum(string sourcePath, ReadOnlySpan<byte> payload)
    {
        var file = new FileInfo(sourcePath);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(typeof(MapPipelineStore).Module.ModuleVersionId.ToByteArray());
        hash.AppendData(typeof(MapPipelineArchive).Module.ModuleVersionId.ToByteArray());
        hash.AppendData(typeof(MapRenderScene).Module.ModuleVersionId.ToByteArray());
        hash.AppendData(Encoding.UTF8.GetBytes(sourcePath));
        hash.AppendData(BitConverter.GetBytes(file.Length));
        hash.AppendData(BitConverter.GetBytes(file.LastWriteTimeUtc.Ticks));
        hash.AppendData(payload);
        return hash.GetHashAndReset();
    }

    internal static MapPipelineArchive? Read(string sourcePath)
    {
        try
        {
            string path = CachePath(sourcePath);
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length <= SHA256.HashSizeInBytes + sizeof(int) || stream.Length > MaxArchiveSize)
                return null;

            Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
            stream.ReadExactly(checksum);
            byte[] payload = new byte[stream.Length - checksum.Length];
            stream.ReadExactly(payload);
            if (!checksum.SequenceEqual(Checksum(sourcePath, payload)))
                return null;

            int size = BinaryPrimitives.ReadInt32LittleEndian(payload);
            if (size is <= 0 or > MaxArchiveSize) return null;
            byte[] json = new byte[size];
            if (!BrotliDecoder.TryDecompress(payload.AsSpan(sizeof(int)), json, out int written) || written != size)
                return null;
            var archive = JsonSerializer.Deserialize<MapPipelineArchive>(json);
            return archive is not null && archive.IsValid() ? archive : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            LivePreviewDebugDump.Write($"Could not read the render cache - {error.Message}");
            return null;
        }
    }

    internal static void Save(string sourcePath, MapPipelineArchive archive, int generation)
    {
        if (generation != Generation || archive.Pipelines.Length == 0) return;
        try
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(archive);
            if (json.Length > MaxArchiveSize) return;
            using var payload = new MemoryStream();
            payload.Write(BitConverter.GetBytes(json.Length));
            using (var encoder = new BrotliStream(payload, CompressionLevel.Fastest, leaveOpen: true))
                encoder.Write(json);
            var bytes = payload.GetBuffer().AsSpan(0, (int)payload.Length);
            byte[] checksum = Checksum(sourcePath, bytes);
            string path = CachePath(sourcePath);
            lock (Gate)
            {
                if (generation != Generation) return;
                ReplaceArchive(path, checksum, bytes);
                TrimToBudget();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            LivePreviewDebugDump.Write($"Could not save the render cache - {error.Message}");
        }
    }

    private static void ReplaceArchive(string path, ReadOnlySpan<byte> checksum, ReadOnlySpan<byte> payload)
    {
        string directory = DirectoryPath;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(checksum);
                stream.Write(payload);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void TrimToBudget()
    {
        long remaining = DiskBudget;
        foreach (var file in Entries().OrderByDescending(file => file.LastWriteTimeUtc))
        {
            remaining -= file.Length;
            if (remaining < 0) file.Delete();
        }
    }

    internal static void Clear()
    {
        lock (Gate)
        {
            Interlocked.Increment(ref _generation);
            if (!Directory.Exists(DirectoryPath)) return;
            foreach (var file in Entries())
                file.Delete();
        }
    }

    private static IEnumerable<FileInfo> Entries() =>
        new DirectoryInfo(DirectoryPath).EnumerateFiles("*" + Extension)
            .Where(file => file.Name.Length == SHA256.HashSizeInBytes * 2 + Extension.Length &&
                Path.GetFileNameWithoutExtension(file.Name).All(char.IsAsciiHexDigit));
}
