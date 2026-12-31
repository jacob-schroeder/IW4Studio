using System.Security.Cryptography;
using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.IO;
using IW4.Game.Zone;
using IW4.Loaders.IO;
using IW4.Loaders.Streaming.Images;
using IW4.Loaders.Streaming.Sound;
using IW4.Runtime.Assets;
using IW4.Runtime.Assets.Images;
using IW4.Runtime.Assets.Sound;
using IW4.Runtime.Database;
using IW4.Runtime.Diagnostics;
using IW4.Streaming.Images;
using IW4.Streaming.Sound;
using static IW4.Game.Zone.XZoneFlags;

namespace IW4.Loaders.Database;

// Captured targets own the decoded tape. Streamed dependencies keep only their frame index.
public sealed record LoadedXZone(string SourceName, XZone Zone, DbLoadContext Context, DbHeader Header,
    XFile XFile, XAssetListSnapshot XAssetList, IReadOnlyList<XAssetLoadResult> LoadedAssets,
    IReadOnlyList<string> Warnings, ZoneObjectObservation? Observation)
{
    public ReadOnlyMemory<byte> DecodedZone => Context.DecodedZoneBytes.GetValueOrDefault();
    public ReadOnlyMemory<byte> SourceSha256 { get; init; }

    public TAsset? GetSingleAsset<TAsset>() where TAsset : class =>
        LoadedAssets.Select(row => row.Asset).OfType<TAsset>().SingleOrDefault();

    // A source can be replaced between opening and saving. Verify the bytes
    // actually read into the encoder's buffer before reusing any frame.
    public int ReadMatchingPackedFrame(Stream source, int decodedOffset, ReadOnlySpan<byte> page, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (page.Length != DbPackedStreamReader.FullBlockSize ||
            !Context.PackedFrames.TryGetValue(decodedOffset, out var frame) ||
            !page.SequenceEqual(ZoneBytes.Slice(decodedOffset, page.Length)))
            return 0;
        var bytes = destination[..frame.Length];
        source.Position = frame.Offset;
        source.ReadExactly(bytes);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return digest.SequenceEqual(frame.Digest) ? frame.Length : 0;
    }
    public ReadOnlySpan<byte> ZoneBytes => DecodedZone.Span;
    public IGfxImagePayloadResolver ImagePayloadResolver { get; init; } = UnavailableGfxImagePayloadResolver.Instance;
    public ISoundPayloadResolver SoundPayloadResolver { get; init; } = UnavailableSoundPayloadResolver.Instance;
}

public static class DbRuntimeLoaderExtensions
{
    public static DbLoadContext CreateLoadContext(this DbRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.ThrowIfFaulted();
        return new(runtime.AssetPool, runtime.ScriptStrings, runtime.MaterialTechniqueStateCache,
            runtime.GfxImageRuntimeRegistrationHooks, runtime.AssetRuntimeLifecycle);
    }
}

// A session owns an ordered load history while each zone retains separate XZoneMemory and shares the
// runtime asset pool.
public sealed class DbLoadSession : IDisposable
{
    readonly List<LoadedXZone> history = [];
    readonly IReadOnlyList<LoadedXZone> view;
    readonly List<(GfxImageStreamResolver Images, StreamedSoundResolver Sounds)> payloads = [];
    readonly SysFileSystem files = new();
    readonly DbZoneLoader loader;
    readonly Action<XAssetLoadProgress>? report;
    readonly bool ownsDatabase;
    uint language;
    int closed;

    public DbLoadSession(Action<XAssetLoadProgress>? assetProgress = null, DbRuntime? runtime = null,
        uint selectedLanguageMask = 0)
    {
        if (selectedLanguageMask is not 0 && !DbLanguageMask.IsSingleLanguage(selectedLanguageMask))
            throw new ArgumentOutOfRangeException(nameof(selectedLanguageMask),
                "A selected language must be zero for automatic selection or contain exactly one supported PS3 IW4 language bit.");

        ownsDatabase = runtime is null;
        loader = new(runtime ?? new DbRuntime());
        view = history.AsReadOnly();
        language = selectedLanguageMask;
        report = assetProgress;
    }

    void EnsureOpen()
    {
        if (Volatile.Read(ref closed) == 1) throw new ObjectDisposedException(nameof(DbLoadSession));
    }

    public DbRuntime Runtime { get { EnsureOpen(); return loader.Runtime; } }
    public XAssetPool AssetPool => Runtime.AssetPool;
    public IReadOnlyList<LoadedXZone> Zones { get { EnsureOpen(); return view; } }
    public IReadOnlyList<LoadedXZone> LoadHistory => Zones;
    public IReadOnlyList<DbLoadedXZone> ActiveZones => Runtime.Zones;
    internal int LoadHistoryCount => Zones.Count;

    internal LoadedXZone ReleaseRetiredAssets(LoadedXZone zone)
    {
        int index = history.FindIndex(item => ReferenceEquals(item, zone));
        if (index < 0 || !zone.Zone.Memory.IsReleased || zone.Observation != null)
            throw new InvalidOperationException("Only a retired, uncaptured dependency can release its loaded assets.");

        zone.Context.ReleaseMaterializations();
        var retired = zone with { LoadedAssets = [] };
        history[index] = retired;
        return retired;
    }

    internal void RollbackLoadHistory(int count)
    {
        var historyCount = LoadHistoryCount;
        if (count < 0 || count > historyCount) throw new ArgumentOutOfRangeException(nameof(count));
        if (historyCount > count)
        {
            foreach (var zone in history.Skip(count)) zone.Context.Blocks.Dependency?.Dispose();
            history.RemoveRange(count, historyCount - count);
        }
    }

    DbLoadContext Start(string source, bool capture = true)
    {
        var ctx = loader.Runtime.CreateLoadContext();
        ctx.SelectedLanguageMask = language;
        ctx.AssetProgress = report;
        ctx.CurrentFastFileSourceName = source;
        ctx.CaptureZoneObject = capture;
        return ctx;
    }

    LoadedXZone Remember(LoadedXZone zone)
    {
        if (language == 0) language = zone.Context.SelectedLanguageMask;
        history.Add(zone);
        return zone;
    }

    public LoadedXZone DB_LoadXZone(byte[] buffer, int length, string sourceName = "<memory>",
        XZoneFlags flags = None, uint unknown48 = 0)
    {
        EnsureOpen();
        return Remember(loader.DB_LoadXZone(buffer, length, Start(sourceName), sourceName, flags, unknown48, Runtime));
    }

    public LoadedXZone DB_LoadXZone(byte[] buffer, int length, XZoneInfo zoneInfo)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneInfo.Name);
        return Remember(loader.DB_LoadXZone(buffer, length, zoneInfo, Start(zoneInfo.Name), Runtime));
    }

    public LoadedXZone DB_LoadXZone(string path, XZoneFlags flags = None, uint unknown48 = 0,
        bool captureZoneObject = true)
    {
        ValidatePath(path);
        return FromDisk(path, path, captureZoneObject,
            (file, handle, context) => loader.DB_LoadXZone(file, handle, context, flags, unknown48, Runtime));
    }

    public LoadedXZone DB_LoadXZone(string path, XZoneInfo zoneInfo) =>
        DB_LoadXZone(path, zoneInfo, captureZoneObject: true, shareBlockPayloads: false);

    internal LoadedXZone DB_LoadXZone(string path, XZoneInfo zoneInfo, bool captureZoneObject, bool shareBlockPayloads,
        bool deferPayloads = false, bool retainAssetRows = true)
    {
        ValidatePath(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneInfo.Name);
        return FromDisk(path, zoneInfo.Name, captureZoneObject, (file, handle, context) =>
        {
            context.Blocks.ShareBlockPayloads = shareBlockPayloads;
            context.RetainAssetRows = retainAssetRows;
            return loader.DB_LoadXZone(file, handle, zoneInfo, context, Runtime);
        }, deferPayloads);
    }

    void ValidatePath(string path)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
    }

    LoadedXZone FromDisk(string path, string logicalName, bool capture,
        Func<DbFile, SysFileHandle, DbLoadContext, LoadedXZone> read, bool deferPayloads = false)
    {
        var ctx = Start(Path.GetFileName(path), capture);
        var handle = files.Sys_OpenFile(path, deferPayloads ? FileShare.Read | FileShare.Delete : FileShare.Read);
        bool retained = false;
        try
        {
            if (deferPayloads) ctx.Blocks.Dependency = new(handle);
            var zone = read(new DbFile(handle.File, Path.GetFileNameWithoutExtension(logicalName)), handle, ctx);
            if (capture)
            {
                // Fingerprint the same open file for byte-preserving saves, without retaining packed data.
                handle.Handle.Position = 0;
                zone = zone with { SourceSha256 = SHA256.HashData(handle.Handle) };
            }
            if (ctx.Blocks.Dependency is { HasPayloads: false }) ctx.Blocks.Dependency = null;
            zone = BindExternalPayloads(zone, path);
            Remember(zone);
            retained = ctx.Blocks.Dependency != null;
            return zone;
        }
        finally
        {
            if (!retained) handle.Dispose();
        }
    }

    LoadedXZone BindExternalPayloads(LoadedXZone zone, string path)
    {
        var images = new GfxImageStreamResolver(zone.Header, path);
        var sounds = new StreamedSoundResolver(path);
        try
        {
            zone = zone with
            {
                ImagePayloadResolver = new GfxImageStreamPayloadResolver(images),
                SoundPayloadResolver = new StreamedSoundPayloadResolver(sounds)
            };
            payloads.Add((images, sounds));
            return zone;
        }
        catch
        {
            sounds.Dispose();
            images.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) == 1) return;
        try
        {
            if (ownsDatabase)
                loader.Runtime.DB_FreeXZones(DB_ZONE_COMMON | DB_ZONE_UI | DB_ZONE_GAME | DB_ZONE_LOAD | DB_ZONE_DEV);
        }
        finally
        {
            foreach (var zone in history) zone.Context.Blocks.Dependency?.Dispose();
            foreach (var pair in payloads) pair.Sounds.Dispose();
            foreach (var pair in payloads) pair.Images.Dispose();
            payloads.Clear();
        }
    }
}
