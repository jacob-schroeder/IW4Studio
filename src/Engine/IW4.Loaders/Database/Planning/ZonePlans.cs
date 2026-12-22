using IW4.Game.Zone;
using static IW4.Game.Zone.XZoneFlags;

namespace IW4.Loaders.Database.Planning;

public sealed record DbZoneCatalogEntry(string ZoneName, string Path);

// Case-insensitive catalog of physical .ff files. Dependency policy belongs to the planners.
public sealed class DbZoneCatalog
{
    static readonly string[] Packs = ["mappack1", "mappack2"];
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    readonly Dictionary<string, DbZoneCatalogEntry> files = new(Names);
    public string RootDirectory { get; }
    public IReadOnlyList<DbZoneCatalogEntry> Entries { get; }

    public DbZoneCatalog(string directory) : this(directory, []) { }

    public DbZoneCatalog(string directory, IEnumerable<string> additionalDirectories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(additionalDirectories);
        RootDirectory = Path.GetFullPath(directory);
        RequireDirectory(RootDirectory);
        var roots = additionalDirectories.Select(Path.GetFullPath).Prepend(RootDirectory).Distinct(Names).ToArray();
        foreach (var root in roots)
        {
            RequireDirectory(root);
            foreach (var file in Directory.EnumerateFiles(root, "*.ff"))
            {
                var path = Path.GetFullPath(file);
                var key = Path.GetFileNameWithoutExtension(path);
                if (!files.TryAdd(key, new(key, path)))
                    throw new InvalidDataException($"Fastfile catalog contains duplicate logical zone '{key}'.");
            }
        }
        Entries = files.Values.OrderBy(file => file.ZoneName, Names).ToList().AsReadOnly();
    }

    static void RequireDirectory(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Fastfile directory '{path}' does not exist.");
    }

    public static string NormalizeZoneName(string nameOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nameOrPath);
        return Path.GetFileNameWithoutExtension(nameOrPath.Trim());
    }

    public bool TryGet(string zoneName, out DbZoneCatalogEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneName);
        return files.TryGetValue(NormalizeZoneName(zoneName), out entry!);
    }

    public string ExpectedPath(string zoneName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneName);
        return Path.Combine(RootDirectory, $"{NormalizeZoneName(zoneName)}.ff");
    }

    public static string ResolveDependencyDirectory(string targetPath)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(targetPath)) ??
            throw new InvalidDataException($"Fastfile path '{targetPath}' has no containing directory.");
        if (!Packs.Contains(Path.GetFileName(parent), Names)) return parent;
        return Directory.GetParent(parent)?.FullName ??
            throw new InvalidDataException($"Fastfile path '{targetPath}' has no dependency root.");
    }

    public static IEnumerable<string> ResolveAdditionalDependencyDirectories(string directory)
    {
        foreach (var pack in Packs)
        {
            var candidate = Path.Combine(directory, pack);
            if (Directory.Exists(candidate)) yield return candidate;
        }
    }
}

public sealed record DbZonePlanRequest(XZoneInfo ZoneInfo, string? FastFilePath,
    bool FileExists, bool MissingIsNonFatal, DbZonePlanPosition Position)
{
    public bool IsLoad => ZoneInfo.Name != null && ZoneInfo.AllocFlags != None;
    public bool IsFreeOnly => ZoneInfo.Name is null && ZoneInfo.FreeFlags != None;
    public bool IsTarget => Position == DbZonePlanPosition.Target;
}

public sealed class DbZoneLoadPlan
{
    public string TargetZoneName { get; }
    public DbZonePlanScope Scope { get; }
    public IReadOnlyList<DbLoadXAssetsBatch> Batches { get; }
    public IReadOnlyList<DbZonePlanRequest> Requests { get; }
    public IReadOnlyList<DbZonePlanRequest> RequestsInScope { get; }
    public DbZonePlanRequest Target { get; }

    public DbZoneLoadPlan(string targetZoneName, DbZonePlanScope scope, IReadOnlyList<DbLoadXAssetsBatch> batches)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetZoneName);
        ArgumentNullException.ThrowIfNull(batches);
        (TargetZoneName, Scope) = (targetZoneName, scope);
        Batches = batches.ToList().AsReadOnly();
        var rows = Batches.SelectMany(batch => batch.Requests).ToList();
        var at = rows.FindIndex(request => request.IsTarget);
        if (at < 0 || rows.FindLastIndex(request => request.IsTarget) != at)
            throw new InvalidDataException("A dependency plan must contain exactly one target request.");
        Target = rows[at];
        Requests = rows.AsReadOnly();
        RequestsInScope = scope == DbZonePlanScope.ThroughTarget ? rows.GetRange(0, at + 1).AsReadOnly() : Requests;
    }
}

// The default multiplayer plan identifies map targets through the engine mp_ naming convention.
public sealed class DefaultMpZoneLoadPlanner(DbZoneCatalog catalog)
{
    static readonly string[] Core = ["code_post_gfx_mp", "patch_mp"];
    static readonly string[] Ui = ["dlc2_ui_mp", "dlc1_ui_mp", "ui_mp"];
    const string Common = "common_mp", Custom = "custom_ui_mp";
    const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    readonly DbZoneCatalog files = catalog ?? throw new ArgumentNullException(nameof(catalog));

    static string Level(string name) => name.EndsWith("_load", IgnoreCase) ? name[..^5] : name;
    static bool IsLevel(string name) => name.StartsWith("mp_", IgnoreCase) && Level(name).Length > 3;

    public static bool SupportsTarget(string targetNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(targetNameOrPath)) return false;
        string name = DbZoneCatalog.NormalizeZoneName(targetNameOrPath);
        return Core.Contains(name, Names) || Ui.Contains(name, Names) ||
            Names.Equals(Common, name) || Names.Equals(Custom, name) || IsLevel(name);
    }

    public DbZoneLoadPlan Build(string targetNameOrPath, DbZonePlanScope scope = DbZonePlanScope.ThroughTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetNameOrPath);
        bool physical = Path.IsPathRooted(targetNameOrPath) ||
            targetNameOrPath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0;
        return Plan(DbZoneCatalog.NormalizeZoneName(targetNameOrPath), scope,
            physical ? Path.GetFullPath(targetNameOrPath) : null);
    }

    public DbZoneLoadPlan BuildWithTargetOverride(string targetZoneName, string targetFastFilePath,
        DbZonePlanScope scope = DbZonePlanScope.ThroughTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetZoneName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFastFilePath);
        return Plan(DbZoneCatalog.NormalizeZoneName(targetZoneName), scope, Path.GetFullPath(targetFastFilePath));
    }

    static XZoneFlags Category(string name)
    {
        if (Ui.Contains(name, Names) || Names.Equals(name, Custom)) return DB_ZONE_UI;
        if (name.EndsWith("_load", IgnoreCase)) return DB_ZONE_LOAD;
        return name.StartsWith("mp_", IgnoreCase) ? DB_ZONE_GAME : DB_ZONE_COMMON;
    }

    DbZoneLoadPlan Plan(string name, DbZonePlanScope scope, string? path)
    {
        if (!SupportsTarget(name))
            throw new NotSupportedException($"Zone '{name}' does not use the default multiplayer dependency lifecycle. Open it in isolation or select a profile for its game mode.");

        var position = DbZonePlanPosition.BeforeTarget;
        DbZonePlanRequest Load(string key, XZoneFlags alloc, XZoneFlags free = None)
        {
            bool match = Names.Equals(key, name);
            var here = match ? DbZonePlanPosition.Target : position;
            if (match) position = DbZonePlanPosition.AfterTarget;
            bool optional = !match && (key.StartsWith("patch", IgnoreCase) || key.StartsWith("ez_", IgnoreCase) ||
                key.StartsWith("dlc", IgnoreCase) || key.Contains("_load", IgnoreCase));
            XZoneInfo info = new(key, alloc, free);
            if (match && path != null) return new(info, path, File.Exists(path), false, here);
            bool present = files.TryGet(key, out var entry);
            return new(info, present ? entry.Path : files.ExpectedPath(key), present, optional, here);
        }
        DbZonePlanRequest Release(XZoneFlags flags) =>
            new(new XZoneInfo(null, None, flags), null, true, false, position);

        if (scope == DbZonePlanScope.StructuralSingleZone)
            return new(name, scope, [new DbLoadXAssetsBatch("StructuralSingleZone", true, [Load(name, Category(name))])]);

        List<DbLoadXAssetsBatch> steps = [new("StartupCore", true, [.. Core.Select(name => Load(name, DB_ZONE_COMMON))])];
        if (scope == DbZonePlanScope.StableRuntime || !Core.Contains(name, Names))
        {
            var startup = Ui.Select(name => Load(name, DB_ZONE_UI)).ToList();
            startup.Add(Load(Common, DB_ZONE_COMMON));
            if (files.TryGet(Custom, out _) || Names.Equals(Custom, name)) startup.Add(Load(Custom, DB_ZONE_UI));
            steps.Add(new("StartupUiCommon", false, startup));
        }
        if (IsLevel(name))
        {
            const XZoneFlags transient = DB_ZONE_LOAD | DB_ZONE_DEV;
            var map = Level(name);
            steps.Add(new("LevelPreload", true, [Load(map + "_load", DB_ZONE_LOAD, transient)]));
            steps.Add(new("LevelRetireUiAndGame", false, [Release(DB_ZONE_UI | DB_ZONE_GAME)]));
            steps.Add(new("LevelGame", false, [Load(map, DB_ZONE_GAME)]));
            if (scope == DbZonePlanScope.StableRuntime || name.Length != map.Length)
                steps.Add(new("LevelRetireLoadAndDev", false, [Release(transient)]));
        }
        return new(name, scope, steps);
    }
}
