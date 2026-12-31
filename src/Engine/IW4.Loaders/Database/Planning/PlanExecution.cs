using IW4.Game.Zone;
using IW4.Runtime.Database;

namespace IW4.Loaders.Database.Planning;

public sealed record DbZonePlanExecutionResult(IReadOnlyList<LoadedXZone> LoadedZones, LoadedXZone Target);

// Each DB_LoadXAssets batch applies all free flags before loading any named row.
public static class DbLoadPlanExecutor
{
    public static DbZonePlanExecutionResult Execute(DbZoneLoadPlan plan, DbLoadSession session,
        Action<DbZonePlanRequest, LoadedXZone>? onZoneLoaded = null, bool captureTargetZoneObject = true,
        bool deferDependencyPayloads = false, bool retainDependencyRows = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(session);
        var scoped = plan.RequestsInScope;
        foreach (var row in scoped)
            if (row.IsLoad && !row.MissingIsNonFatal && !row.FileExists)
                throw new FileNotFoundException($"Required zone '{row.ZoneInfo.Name}' was not found.", row.FastFilePath);

        var zones = new List<LoadedXZone>();
        LoadedXZone? target = null;
        int cursor = 0;
        foreach (var group in plan.Batches)
        {
            if (cursor == scoped.Count) break;
            var work = group.Requests.Take(scoped.Count - cursor).ToList();
            cursor += work.Count;
            // The history retains semantic assets even after a later batch frees their zone.
            // A small payload in a retired zone must not keep the entire block alive.
            var laterFreeFlags = XZoneFlags.None;
            for (int i = cursor; i < scoped.Count; i++)
                laterFreeFlags |= scoped[i].ZoneInfo.FreeFlags;
            var checkpoint = session.LoadHistoryCount;
            // DB_FreeXZones already owns rollback and finalization for a standalone release.
            // A mixed batch must keep its snapshot until the last load succeeds.
            bool singleRelease = work is [{ IsLoad: false, ZoneInfo.FreeFlags: not XZoneFlags.None }]
                && !session.Runtime.HasActiveBatchTransaction;
            using var batch = singleRelease ? null : session.Runtime.BeginBatchTransaction();
            var freed = XZoneFlags.None;
            try
            {
                foreach (var row in work)
                {
                    var flags = row.ZoneInfo.FreeFlags;
                    if (flags == XZoneFlags.None) continue;
                    session.Runtime.DB_FreeXZones(flags);
                    freed |= flags;
                }
                foreach (var row in work)
                {
                    if (!(row.IsLoad && row.FileExists)) continue;
                    var info = new XZoneInfo(row.ZoneInfo.Name, row.ZoneInfo.AllocFlags, XZoneFlags.None);
                    bool capture = captureTargetZoneObject && row.IsTarget;
                    var result = session.DB_LoadXZone(row.FastFilePath!, info,
                        captureZoneObject: capture,
                        shareBlockPayloads: !deferDependencyPayloads && !row.IsTarget && (info.AllocFlags & laterFreeFlags) == 0,
                        deferPayloads: deferDependencyPayloads && !capture,
                        retainAssetRows: row.IsTarget || retainDependencyRows);
                    zones.Add(result);
                    onZoneLoaded?.Invoke(row, result);
                    if (row.IsTarget) target = result;
                }
                batch?.Commit();
            }
            catch
            {
                session.RollbackLoadHistory(checkpoint);
                throw;
            }

            // Only discard UI rows after retirement commits. Retired preload rows still
            // supply the map briefing, and a target always keeps its authoring input.
            if (deferDependencyPayloads && (freed & XZoneFlags.DB_ZONE_UI) != 0)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var zone = zones[i];
                    if (zone.Zone.Flags == XZoneFlags.DB_ZONE_UI && zone.Zone.Memory.IsReleased &&
                        !ReferenceEquals(zone, target) && (!retainDependencyRows || zone.LoadedAssets.Count != 0))
                        zones[i] = session.ReleaseRetiredAssets(zone);
                }
            }
        }
        return new(zones.AsReadOnly(), target ??
            throw new InvalidOperationException("The target request did not produce a loaded zone."));
    }
}

public enum DbDependencyRequestLoadStatus { Loaded, SkippedOptional }
public sealed record DbDependencyRequestStatus(string PhysicalPath, DbDependencyRequestLoadStatus Status, bool IsTarget);
public sealed record DbDependencyLoadedZone(LoadedXZone LoadResult, string PhysicalPath, bool IsTarget, bool IsActive,
    Ps3ZoneMemory PeakContribution);
public sealed record DbDependencyLoadExecution(IReadOnlyList<DbDependencyLoadedZone> LoadedZones,
    IReadOnlyList<DbDependencyRequestStatus> Requests);

public static class DbDefaultZoneDependencyLoader
{
    public const string DefaultMpProfile = "default_mp", DefaultSpProfile = "default_sp";

    public static string ResolveProfile(string targetNameOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetNameOrPath);
        if (DefaultMpZoneLoadPlanner.SupportsTarget(targetNameOrPath)) return DefaultMpProfile;
        if (DefaultSpZoneLoadPlanner.SupportsTarget(targetNameOrPath)) return DefaultSpProfile;
        var name = DbZoneCatalog.NormalizeZoneName(targetNameOrPath);
        throw new NotSupportedException($"Zone '{name}' does not match the default multiplayer or single-player dependency lifecycle. Open it in isolation.");
    }

    public static DbDependencyLoadExecution Execute(DbLoadSession session, string targetPath,
        string profileName, string dependencyDirectory, IEnumerable<string> additionalDependencyDirectories,
        Action<LoadedXZone> beforeTargetChanges)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(dependencyDirectory);
        ArgumentNullException.ThrowIfNull(additionalDependencyDirectories);
        ArgumentNullException.ThrowIfNull(beforeTargetChanges);

        var files = new DbZoneCatalog(dependencyDirectory, additionalDependencyDirectories);
        const DbZonePlanScope scope = DbZonePlanScope.StableRuntime;
        var plan = profileName switch
        {
            DefaultSpProfile => new DefaultSpZoneLoadPlanner(files).Build(targetPath, scope),
            DefaultMpProfile => new DefaultMpZoneLoadPlanner(files).Build(targetPath, scope),
            _ => throw new NotSupportedException($"Studio dependency profile '{profileName}' is not available.")
        };
        var rows = plan.RequestsInScope;
        // Later loads can replace providers, and a retired target loses its registration.
        // Retiring just the map preload leaves the game zone's own providers intact.
        bool freezeTarget = rows.Any(request =>
            request.Position == DbZonePlanPosition.AfterTarget &&
            ((request.ZoneInfo.FreeFlags & plan.Target.ZoneInfo.AllocFlags) != 0 ||
             request.IsLoad && request.FileExists));
        // A map can overlap its preload after UI retirement. Measure each arena
        // while the target is resident so an edited target can replace it once.
        DbZoneHandle targetHandle = default;
        Ps3ZoneMemory peak = default;
        HashSet<DbZoneHandle> mainPeak = [], localPeak = [];
        var dependencies = new Dictionary<DbZoneHandle, Ps3ZoneMemory>();
        var run = DbLoadPlanExecutor.Execute(plan, session, (request, zone) =>
        {
            if (request.IsTarget)
            {
                targetHandle = zone.Context.ZoneOwner;
                if (freezeTarget) beforeTargetChanges(zone);
            }
            else dependencies.Add(zone.Context.ZoneOwner, Ps3ZoneMemory.Measure(zone.XFile));

            var resident = session.ActiveZones;
            if (targetHandle.IsNone || !resident.Any(active => active.Handle == targetHandle)) return;
            Ps3ZoneMemory current = default;
            foreach (var activeZone in resident)
                current += dependencies.GetValueOrDefault(activeZone.Handle);
            // Main and RSX can peak in different batches, before a preload is retired.
            if (current.MainBytes > peak.MainBytes) mainPeak = resident.Select(active => active.Handle).ToHashSet();
            if (current.LocalBytes > peak.LocalBytes) localPeak = resident.Select(active => active.Handle).ToHashSet();
            peak = new(Math.Max(peak.MainBytes, current.MainBytes), Math.Max(peak.LocalBytes, current.LocalBytes));
        }, deferDependencyPayloads: true);

        if (rows.Count(request => request.IsLoad && request.FileExists) != run.LoadedZones.Count)
            throw new InvalidDataException("The dependency-plan execution did not preserve one physical source path for every loaded zone.");
        var active = session.ActiveZones.Select(zone => zone.Handle).ToHashSet();
        var results = new List<DbDependencyLoadedZone>();
        var statuses = new List<DbDependencyRequestStatus>();
        foreach (var row in rows.Where(request => request.IsLoad))
        {
            var path = row.FastFilePath ?? throw new InvalidDataException(row.FileExists
                ? "A loaded dependency request has no physical path." : "A dependency request has no physical path.");
            if (row.FileExists)
            {
                var zone = run.LoadedZones[results.Count];
                bool isTarget = ReferenceEquals(zone, run.Target);
                DbZoneHandle handle = zone.Context.ZoneOwner;
                Ps3ZoneMemory memory = dependencies.GetValueOrDefault(handle);
                var contribution = new Ps3ZoneMemory(mainPeak.Contains(handle) ? memory.MainBytes : 0,
                    localPeak.Contains(handle) ? memory.LocalBytes : 0);
                results.Add(new(zone, path, isTarget, active.Contains(handle), contribution));
            }
            else if (!row.MissingIsNonFatal)
                throw new InvalidDataException("A completed dependency plan contains a missing required request.");
            statuses.Add(new(path, row.FileExists ? DbDependencyRequestLoadStatus.Loaded :
                DbDependencyRequestLoadStatus.SkippedOptional, row.IsTarget));
        }
        return new(results.AsReadOnly(), statuses.AsReadOnly());
    }

    public static LoadedXZone LoadIsolatedCandidateForValidation(DbLoadSession session, string candidatePath)
    {
        ArgumentNullException.ThrowIfNull(session);
        var file = Path.GetFileName(candidatePath);
        var zone = session.DB_LoadXZone(candidatePath, new XZoneInfo(file, XZoneFlags.DB_ZONE_DEV, XZoneFlags.None),
            captureZoneObject: false, shareBlockPayloads: false, deferPayloads: true);
        ValidatePs3VertexShaderCapacity(session, zone.Zone.Name);
        return zone;
    }

    public static LoadedXZone LoadDefaultMpCandidateForValidation(DbLoadSession session, string targetZoneName,
        string candidatePath, string dependencyDirectory, IEnumerable<string> additionalDependencyDirectories)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetZoneName);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dependencyDirectory);
        ArgumentNullException.ThrowIfNull(additionalDependencyDirectories);
        var planner = new DefaultMpZoneLoadPlanner(new(dependencyDirectory, additionalDependencyDirectories));
        var candidate = planner.BuildWithTargetOverride(targetZoneName, candidatePath, DbZonePlanScope.StableRuntime);
        return DbLoadPlanExecutor.Execute(candidate, session,
            (_, zone) => ValidatePs3VertexShaderCapacity(session, zone.Zone.Name),
            captureTargetZoneObject: false, deferDependencyPayloads: true, retainDependencyRows: false).Target;
    }

    public static void ValidatePs3VertexShaderCapacity(DbLoadSession session, string loadedZoneName)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(loadedZoneName);
        int total = session.AssetPool.CountFullVertexShaderProviders();
        if (total > 1024)
            throw new InvalidDataException($"PS3 vertex-shader asset capacity was exceeded after loading zone '{loadedZoneName}': {total} full providers are resident; the limit is 1024.");
    }
}
