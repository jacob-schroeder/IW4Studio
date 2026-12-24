using IW4.Game.Database;
using IW4.Game.Database.Streaming;
using IW4.Game.IO;
using IW4.Game.Zone;
using IW4.Loaders.Assets;
using IW4.Loaders.IO;
using IW4.Runtime.Assets;
using IW4.Runtime.Assets.Lifecycle;
using IW4.Runtime.Database;
using IW4.Runtime.Strings;

namespace IW4.Loaders.Database;

// Coordinates a single DB_LoadXZone call. The outer planner owns free-before-load batch ordering.
public sealed class DbZoneLoader(DbRuntime? runtime = null)
{
    DbRuntime? database = runtime;
    readonly SysFileSystem fs = new();
    readonly DbHeaderReader headers = new();
    readonly XFileHeaderReader layouts = new();
    readonly DbPackedStreamReader compression = new();
    readonly XAssetListReader lists = new();
    readonly XAssetDispatcher dispatcher = new();

    public DbRuntime Runtime => database ??= new DbRuntime();

    // COMMON, LOAD, and DEV use allocator 0. Other exact values, including combined masks, use allocator 1.
    public static int DB_GetZoneAllocType(XZoneFlags zoneFlags) => zoneFlags switch
    {
        XZoneFlags.DB_ZONE_COMMON or XZoneFlags.DB_ZONE_DEV or XZoneFlags.DB_ZONE_LOAD => 0,
        _ => 1
    };

    static string Name(XZoneInfo zoneInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneInfo.Name);
        if (zoneInfo.FreeFlags == XZoneFlags.None) return zoneInfo.Name;
        throw new NotSupportedException($"XZoneInfo.FreeFlags 0x{unchecked((uint)zoneInfo.FreeFlags):X8} must be executed by the outer DB_LoadXAssets plan; the single-zone loader will not reorder or ignore it.");
    }

    DbRuntime Bind(DbLoadContext? ctx, DbRuntime? requested)
    {
        database ??= requested ?? new DbRuntime(ctx?.AssetPool, ctx?.ScriptStrings, ctx?.MaterialTechniqueStateCache,
            ctx?.GfxImageRuntimeRegistrationHooks, ctx?.AssetRuntimeLifecycle);
        if (requested != null && !ReferenceEquals(database, requested))
            throw new InvalidOperationException("A DbZoneLoader is bound to one DbRuntime. Create another loader for a different runtime.");
        if (ctx == null) return database;

        static void Match(object? left, object? right, string service)
        {
            if (!ReferenceEquals(left, right))
                throw new InvalidOperationException($"DB_LoadXZone requires the load context and DbRuntime to share {service}.");
        }

        Match(ctx.AssetPool, database.AssetPool, "one global XAssetPool");
        Match(ctx.ScriptStrings, database.ScriptStrings, "one global script-string table");
        Match(ctx.MaterialTechniqueStateCache, database.MaterialTechniqueStateCache, "one process-global material technique-state cache");
        Match(ctx.GfxImageRuntimeRegistrationHooks, database.GfxImageRuntimeRegistrationHooks, "the same GfxImage runtime registration hooks");
        Match(ctx.AssetRuntimeLifecycle, database.AssetRuntimeLifecycle, "one XAsset runtime lifecycle");
        return database;
    }

    public LoadedXZone DB_LoadXZone(byte[] buffer, int length, XZoneInfo zoneInfo,
        DbLoadContext? context = null, DbRuntime? runtime = null) =>
        DB_LoadXZone(buffer, length, context, Name(zoneInfo), zoneInfo.AllocFlags, 0, runtime);

    public LoadedXZone DB_LoadXZone(byte[] buffer, int length, DbLoadContext? context = null,
        string sourceName = "<memory>", XZoneFlags flags = XZoneFlags.None, uint unknown48 = 0,
        DbRuntime? runtime = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (length < 0 || length > buffer.Length) throw new ArgumentOutOfRangeException(nameof(length));
        using var input = new MemoryStream(buffer, 0, length, false, true);
        using var handle = fs.Sys_OpenFile(input);
        var descriptor = new DbFile(handle.File, Path.GetFileNameWithoutExtension(sourceName));
        var db = Bind(context, runtime);
        context ??= db.CreateLoadContext();
        context.CurrentFastFileSourceName = sourceName;
        return DB_LoadXZone(descriptor, handle, context, flags, unknown48, db);
    }

    public LoadedXZone DB_LoadXZone(DbFile file, SysFileHandle sysFile, XZoneInfo zoneInfo,
        DbLoadContext context, DbRuntime? runtime = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!StringComparer.OrdinalIgnoreCase.Equals(file.Name, Path.GetFileNameWithoutExtension(Name(zoneInfo))))
            throw new InvalidOperationException($"XZoneInfo name '{zoneInfo.Name}' does not match DBFile '{file.Name}'.");
        return DB_LoadXZone(file, sysFile, context, zoneInfo.AllocFlags, 0, runtime);
    }

    static void CheckArguments(DbFile file, SysFileHandle sysFile, DbLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(sysFile);
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(sysFile.File, file.SysFile))
            throw new ArgumentException("The DBFile descriptor does not match the open handle.", nameof(sysFile));
    }

    public LoadedXZone DB_LoadXZone(DbFile file, SysFileHandle sysFile, DbLoadContext context,
        XZoneFlags flags = XZoneFlags.None, uint unknown48 = 0, DbRuntime? runtime = null)
    {
        CheckArguments(file, sysFile, context);
        var db = Bind(context, runtime);
        db.ThrowIfFaulted();
        if (context.Blocks.ZoneMemory != null)
            throw new InvalidOperationException("A DbLoadContext is bound to one XZone. Create a new context for each DB_LoadXZone call.");

        return Atomic(context, db, () =>
        {
            using var scan = context.Blocks.Dependency is { } source
                ? new DependencyScan(sysFile, source, context) : null;
            var state = scan?.ReadHeader(headers, layouts) ?? DB_InitLoadXFile(file, sysFile, context);
            var storage = db.ZoneMemoryAllocator.DB_AllocXZoneMemory(state.XFile, file.Name,
                sparsePayloads: scan != null || context.CaptureZoneObject);
            context.Blocks.DB_InitStreams(storage);
            var pending = new XZone(file, unknown48, flags, DB_GetZoneAllocType(flags), storage);
            db.BeginXZoneLoad(pending, context);
            var result = Materialize(storage, file, state, context, pending, scan);
            db.StageXZone(pending, context);
            db.DB_PostLoadXZone();
            return result;
        });
    }

    public XFileLoadState DB_InitLoadXFile(DbFile file, SysFileHandle sysFile, DbLoadContext context)
    {
        CheckArguments(file, sysFile, context);
        var input = DbPackedStreamReader.OpenInput(sysFile);
        var header = headers.Read(input, context);
        ReadOnlyMemory<byte> tape = compression.ReadZoneMemory(input, header.FileSize, context.Diagnostics,
            context.CaptureZoneObject ? context : null);
        context.DecodedZoneBytes = tape;
        var decoded = new FastFileCursor(tape, decodedTapeBaseOffset: 0);
        var layout = layouts.Read(decoded);
        if (context.CaptureZoneObject) context.BeginZoneObjectCapture(tape, layout);
        return new(header, layout, tape, decoded.Offset);
    }

    public LoadedXZone DB_LoadXFile(XZoneMemory zoneMemory, DbFile file, XFileLoadState loadState,
        DbLoadContext context, XZone zone)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Atomic(context, null, () => Materialize(zoneMemory, file, loadState, context, zone));
    }

    // A batch retains global snapshots through publication. Standalone loads keep their own
    // transaction boundary.
    static LoadedXZone Atomic(DbLoadContext ctx, DbRuntime? db, Func<LoadedXZone> load)
    {
        // A batch already holds the three global snapshots through publication.
        bool shared = db?.HasActiveBatchTransaction == true;
        using XAssetPoolTransaction? assets = shared ? null : ctx.AssetPool.BeginTransaction();
        using ScriptStringTableTransaction? strings = shared ? null : ctx.ScriptStrings.BeginTransaction();
        using MaterialTechniqueStateCacheTransaction? materials = shared ? null : ctx.MaterialTechniqueStateCache.BeginTransaction();
        using XAssetRuntimeLifecycleTransaction? lifecycle = db == null ? ctx.AssetRuntimeLifecycle.Dispatcher.BeginTransaction() :
            db.BeginZoneLifecycleTransaction();
        var result = load();
        lifecycle?.Commit();
        materials?.Commit();
        strings?.Commit();
        assets?.Commit();
        return result;
    }

    LoadedXZone Materialize(XZoneMemory zoneMemory, DbFile file, XFileLoadState loadState,
        DbLoadContext context, XZone zone, DependencyScan? scan = null)
    {
        ArgumentNullException.ThrowIfNull(zoneMemory);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(loadState);
        ArgumentNullException.ThrowIfNull(zone);
        if (!ReferenceEquals(zoneMemory, context.Blocks.ZoneMemory))
            throw new InvalidOperationException("DB_InitStreams was not called for the supplied XZoneMemory.");
        if (!ReferenceEquals(file, zone.File) || !ReferenceEquals(zoneMemory, zone.Memory))
            throw new InvalidOperationException("DB_LoadXFile received mismatched XZone, XZoneMemory, and DBFile state.");
        var layout = loadState.XFile;
        if (context.Header != loadState.Header || !Nullable.Equals(context.DecodedZoneBytes, loadState.ZoneBytes)
            || (scan == null) != loadState.ZoneBytes.HasValue)
            throw new InvalidOperationException("DB_LoadXFile received state from a different DB_InitLoadXFile operation.");
        for (int i = 0; i < XZoneMemory.BlockCount; ++i)
        {
            uint length = zoneMemory.Blocks[i].Size;
            if (length != layout.BlockSizes[i])
                throw new InvalidDataException($"XZoneMemory block {(XFileBlockType)i} has size 0x{length:X}; XFile declares 0x{layout.BlockSizes[i]:X}.");
        }

        var tape = loadState.ZoneBytes.GetValueOrDefault();
        var data = scan?.OpenData(layout) ?? new FastFileCursor(tape, decodedTapeBaseOffset: 0);
        data.Skip(loadState.XFileDataOffset);
        var rows = lists.Read(data, context);
        IReadOnlyList<XAssetLoadResult> assets = dispatcher.LoadAll(data, rows, context);
        if (rows.AssetCount != assets.Count)
            throw new InvalidDataException($"DB_LoadXFile materialized {assets.Count} of {rows.AssetCount} XAssets; an incomplete XZone cannot be registered.");

        int end = checked(XFile.SerializedSize + (int)layout.Size);
        if (end != data.Offset)
            throw new InvalidDataException($"Decoded zone semantic traversal ended at 0x{data.Offset:X}, but XFile.Size declares the meaningful end at 0x{end:X}.");
        if (scan != null)
            scan.ValidateTail(end);
        else if (end > tape.Length)
            throw new InvalidDataException($"Zone cursor ended at 0x{end:X}, beyond decoded zone length 0x{tape.Length:X}.");
        else if (tape.Span[end..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException($"Decoded zone has non-zero unparsed tail bytes at 0x{end:X}..0x{tape.Length:X}; an incomplete XZone cannot be registered.");

        var trace = context.ZoneObjectCapture == null ? null : context.FreezeZoneObjectObservation();
        return new(context.CurrentFastFileSourceName, zone, context, loadState.Header, layout, rows,
            assets, context.Diagnostics.Warnings, trace);
    }
}
