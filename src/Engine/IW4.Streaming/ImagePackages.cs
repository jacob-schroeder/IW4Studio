using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using IW4.Game.Assets.Image;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using Microsoft.Win32.SafeHandles;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IW4.Streaming.Images;

// Cache successful package blocks across payloads. A failed open can be retried after the package is repaired.
internal sealed class ImagePackages(string fastFilePath) : IDisposable
{
    const int PageSize = 65536;
    readonly StreamPackagePathResolver paths = new(fastFilePath, "imagefile", "texture stream package",
        DbHeaderImageStreamEntry.GetPackageFileName(DbHeaderImageStreamEntry.NamedFileIndex, fastFilePath));
    readonly ConcurrentDictionary<uint, PendingOpen> files = new();
    readonly Cache<(uint, long)> blocks = new(2048);
    readonly Cache<(DbHeaderImageStreamEntry, int)> parts = new();

    sealed record Package(string Name, SafeFileHandle Handle, long Length);
    sealed class PendingOpen(string path)
    {
        public readonly Lazy<(Package? File, string Error)> Result = new(() => Open(path));
    }
    readonly record struct Slice(byte[] Bytes, long End = 0, string Error = "")
    {
        public Slice(string error) : this([], 0, error) { }
    }

    public bool TryRead(DbHeaderImageStreamEntry entry, int count, out byte[] data, out string reason)
    {
        var slice = parts.Get((entry, count), this, static (key, self) => self.Fetch(key.Item1, key.Item2));
        data = slice.Bytes;
        reason = slice.Error;
        return reason.Length == 0;
    }

    Slice Fetch(DbHeaderImageStreamEntry entry, int count)
    {
        uint file = entry.FileIndex;
        if (file == 0)
            return new("image stream points at the current fastfile; image package resolver only handles external image packages");
        if (!paths.TryResolve(file, out var path, out var error)) return new(error);

        for (int retries = 2; ; retries--)
        {
            try
            {
                var source = files.GetOrAdd(file, static (_, name) => new PendingOpen(name), path);
                Package? package = null;
                try { (package, error) = source.Result.Value; }
                finally
                {
                    if (package == null) files.TryRemove(new KeyValuePair<uint, PendingOpen>(file, source));
                }
                if (package == null) return new(error);
                long at = entry.SourceStart;
                if (at < DbHeader.UnsignedPrefixLength || at >= package.Length)
                    return new($"texture stream source start 0x{entry.SourceStart:X} is outside {package.Name}");

                byte[] output = new byte[count];
                Span<byte> remaining = output;
                int skip = checked((int)entry.BlockOffset);
                while (!remaining.IsEmpty)
                {
                    if (entry.SourceEnd != 0 && at >= entry.SourceEnd)
                        return new($"texture stream entry range 0x{entry.SourceStart:X}-0x{entry.SourceEnd:X} ended before texture payload was complete");
                    var chunk = blocks.Get((file, at), package, static (key, pkg) => Decode(pkg, key.Item2));
                    if (chunk.Error.Length > 0) return chunk;
                    at = chunk.End;
                    if (entry.SourceEnd != 0 && at > entry.SourceEnd)
                        return new($"texture stream package block crossed entry range 0x{entry.SourceStart:X}-0x{entry.SourceEnd:X}");
                    int start = Math.Min(skip, chunk.Bytes.Length);
                    skip -= start;
                    int chunkLength = Math.Min(chunk.Bytes.Length - start, remaining.Length);
                    chunk.Bytes.AsSpan(start, chunkLength).CopyTo(remaining);
                    remaining = remaining[chunkLength..];
                }
                return new(output);
            }
            catch (IOException ex)
            {
                if (retries == 0)
                    return new($"I/O failed while reading {Path.GetFileName(path)} after 3 attempts: {ex.Message}");
            }
        }
    }

    static (Package?, string) Open(string path)
    {
        if (!File.Exists(path)) return (null, $"missing texture stream package {path}");
        var handle = File.OpenHandle(path, access: FileAccess.Read, share: FileShare.Read, options: FileOptions.RandomAccess);
        try
        {
            var pkg = new Package(Path.GetFileName(path), handle, RandomAccess.GetLength(handle));
            var error = HeaderError(pkg);
            if (error == "") return (pkg, "");
            handle.Dispose();
            return (null, error);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    static string HeaderError(Package pkg)
    {
        Span<byte> prefix = stackalloc byte[DbHeader.UnsignedPrefixLength];
        if (pkg.Length < prefix.Length) return $"{pkg.Name} is too small for an image package header";
        if (!Fill(pkg, 0, prefix)) return $"unexpected end of {pkg.Name} while reading image package header";
        var signature = Encoding.Latin1.GetString(prefix.Slice(0, DbHeader.MagicByteLength));
        if (signature != DbHeader.UnsignedMagic && signature != "S1ffu100")
            return $"{pkg.Name} has unexpected package magic '{signature}'";
        var expected = (uint)XFileVersion.ModernWarfare2;
        var version = ReadUInt32BigEndian(prefix.Slice(DbHeader.MagicByteLength));
        return version == expected ? "" : $"{pkg.Name} has unsupported package version {version}; expected {expected}";
    }

    static Slice Decode(Package pkg, long offset)
    {
        Span<byte> tag = stackalloc byte[2];
        if (!Fill(pkg, offset, tag)) return new($"unexpected end of {pkg.Name} while reading package block size");
        int packed = ReadUInt16BigEndian(tag);
        if (packed == 1) return new($"hit package block terminator in {pkg.Name} before texture payload was complete");
        int size = packed > 0 ? packed : PageSize;
        long end = checked(offset + tag.Length + size);
        if (end > pkg.Length) return new($"package block at 0x{offset:X} in {pkg.Name} extends past end of file");

        byte[] source = new byte[size];
        if (!Fill(pkg, end - size, source))
            return new($"unexpected end of {pkg.Name} while reading package block at 0x{offset:X}");
        if (packed == 0) return new(source, end);

        try
        {
            using var stream = new DeflateStream(new MemoryStream(source, false), CompressionMode.Decompress);
            byte[] page = new byte[PageSize];
            int used = 0;
            for (;;)
            {
                used += stream.ReadAtLeast(page.AsSpan(used), page.Length - used, false);
                if (used < page.Length) return new(page[..used], end);
                int extra = stream.ReadByte();
                if (extra == -1) return new(page, end);
                Array.Resize(ref page, checked(used * 2));
                page[used++] = (byte)extra;
            }
        }
        catch (InvalidDataException ex)
        {
            return new($"failed to inflate package block at 0x{offset:X} in {pkg.Name}: {ex.Message}");
        }
    }

    static bool Fill(Package pkg, long position, Span<byte> bytes)
    {
        int done = 0;
        while (done < bytes.Length)
        {
            int bytesRead = RandomAccess.Read(pkg.Handle, bytes[done..], checked(position + done));
            if (bytesRead == 0) return false;
            done += bytesRead;
        }
        return true;
    }

    public void Dispose()
    {
        foreach (var source in files.Values)
            if (source.Result.IsValueCreated) source.Result.Value.File?.Handle.Dispose();
        files.Clear();
        paths.Clear();
        blocks.Clear();
        parts.Clear();
    }

    sealed class Cache<TKey>(int? blockLimit = null) where TKey : notnull
    {
        sealed class Item(Func<Slice> create)
        {
            public readonly Lazy<Slice> Result = new(create);
            public LinkedListNode<TKey>? Node;
        }

        readonly Dictionary<TKey, Item> items = new();
        readonly LinkedList<TKey> recent = new();
        long bytes;

        public Slice Get<T>(TKey key, T state, Func<TKey, T, Slice> load)
        {
            Item pending;
            lock (items)
            {
                if (!items.TryGetValue(key, out pending!))
                    items[key] = pending = new(() => load(key, state));
            }

            Slice result;
            try { result = pending.Result.Value; }
            catch
            {
                lock (items)
                    if (items.GetValueOrDefault(key) == pending) items.Remove(key);
                throw;
            }

            lock (items)
            {
                if (items.GetValueOrDefault(key) != pending) return result;
                if (result.Error.Length > 0)
                {
                    // Only failures for an exact payload survive across requests.
                    if (blockLimit.HasValue) items.Remove(key);
                }
                else if (pending.Node is { } node)
                {
                    recent.Remove(node);
                    recent.AddLast(node);
                }
                else
                {
                    pending.Node = recent.AddLast(key);
                    bytes += result.Bytes.Length;
                    while (bytes > 64L * 1024 * 1024 || recent.Count > blockLimit)
                    {
                        var first = recent.First!.Value;
                        bytes -= items[first].Result.Value.Bytes.Length;
                        recent.RemoveFirst();
                        items.Remove(first);
                    }
                }
            }
            return result;
        }

        public void Clear()
        {
            recent.Clear();
            items.Clear();
            bytes = 0;
        }
    }
}
