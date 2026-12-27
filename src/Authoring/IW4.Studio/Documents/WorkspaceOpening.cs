using IW4.Game.Database;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Linker.Packaging;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;
using IW4.Runtime.Assets;
using IW4.Runtime.Diagnostics;

namespace IW4.Studio.Documents;

public abstract record FastFileOpenMode;
// Open exactly the selected fastfile.
public sealed record Isolated : FastFileOpenMode
{
    public static Isolated Instance { get; } = new();
    private Isolated() { }
}

// Open the target through a default engine dependency lifecycle.
public sealed record ZonePlan : FastFileOpenMode
{
    public string ProfileName { get; }
    public ZonePlan(string profileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        ProfileName = profileName;
    }
}

public static class FastFileOpenProfiles
{
    public static string ResolveForTarget(string targetNameOrPath) =>
        DbDefaultZoneDependencyLoader.ResolveProfile(targetNameOrPath);
}

public sealed record FastFileDocumentOpenRequest
{
    public string Path { get; }
    public FastFileOpenMode Mode { get; }

    public FastFileDocumentOpenRequest(string path, FastFileOpenMode mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        Mode = mode ?? throw new ArgumentNullException(nameof(mode));
    }
}

public sealed record FastFileDependencyNode(string PhysicalPath, DbDependencyRequestLoadStatus Status, bool IsTarget)
{
    public string FileName => Path.GetFileName(PhysicalPath);
}

public sealed class FastFileDependencyGraph
{
    public IReadOnlyList<FastFileDependencyNode> Nodes { get; }
    internal FastFileDependencyGraph(IEnumerable<FastFileDependencyNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        Nodes = Array.AsReadOnly(nodes.ToArray());
        if (Nodes.Count(node => node.IsTarget) != 1)
            throw new ArgumentException("A dependency graph requires exactly one target node.", nameof(nodes));
    }
}

public sealed record WorkspaceZone
{
    public LoadedXZone LoadResult { get; }
    public string PhysicalPath { get; }
    public string LogicalZoneName { get; }
    public bool IsTarget { get; }
    public bool IsActive { get; }
    public Ps3ZoneMemory PeakDependencyContribution { get; init; }

    internal WorkspaceZone(LoadedXZone loadResult, string physicalPath, bool isTarget, bool isActive)
    {
        ArgumentNullException.ThrowIfNull(loadResult);
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalPath);
        (LoadResult, PhysicalPath, LogicalZoneName, IsTarget, IsActive) =
            (loadResult, Path.GetFullPath(physicalPath), loadResult.Zone.Name, isTarget, isActive);
    }
}

public sealed class ScriptStringEditSnapshot
{
    internal FastFileEditingSession Owner { get; }
    public long Revision { get; }
    public IReadOnlyList<ZoneScriptStringRow> Rows { get; }

    internal ScriptStringEditSnapshot(FastFileEditingSession owner, long revision, IReadOnlyList<ZoneScriptStringRow> rows)
        => (Owner, Revision, Rows) = (owner, revision, rows);
}

public sealed class FastFileDocumentService(Action<XAssetLoadProgress>? assetProgress)
{
    public FastFileDocumentService() : this(null) { }

    public FastFileWorkspace CreateBlank(uint languageMask, uint selectedLanguageMask)
    {
        var empty = new LinkAssetPool(Array.Empty<LinkAssetProviderSource>());
        var first = new ZoneLinkRequest(empty, Array.Empty<LinkRoot>(), languageMask, selectedLanguageMask, scriptStrings: []);
        return new FastFileWorkspace(new FastFileDocument(first, DbHeaderAuthoringMetadata.Canonical));
    }

    public FastFileWorkspace OpenWithDefaultProfile(string input)
    {
        var full = Path.GetFullPath(input);
        FastFileOpenMode choice = Isolated.Instance;
        try { choice = new ZonePlan(FastFileOpenProfiles.ResolveForTarget(full)); }
        catch (NotSupportedException) { }
        return Open(new(full, choice));
    }

    public FastFileWorkspace Open(FastFileDocumentOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var session = new DbLoadSession(assetProgress);
        try
        {
            WorkspaceZone[] zones;
            FastFileDependencyGraph graph;
            IReadOnlyList<XAssetProviderContribution>? captured = null;
            LinkAssetPool? pool = null;
            string? profile = null;
            var path = request.Path;

            switch (request.Mode)
            {
                case Isolated:
                {
                    using var access = new SaveReadScope(path);
                    var zone = new WorkspaceZone(session.DB_LoadXZone(path, XZoneFlags.DB_ZONE_DEV), path, true, true);
                    zones = [zone];
                    captured = session.CaptureTargetProviders(zone.LoadResult);
                    graph = new([new FastFileDependencyNode(zone.PhysicalPath, DbDependencyRequestLoadStatus.Loaded, true)]);
                    break;
                }
                case ZonePlan plan:
                {
                    profile = plan.ProfileName;
                    var dir = DbZoneCatalog.ResolveDependencyDirectory(path);
                    using var access = new SaveReadScope(path, dir);
                    var run = DbDefaultZoneDependencyLoader.Execute(session, path, profile, dir,
                        access.AdditionalDirectories,
                        loaded =>
                        {
                            captured = session.CaptureTargetProviders(loaded);
                            pool = loaded.PrepareTargetProviders(captured);
                        });
                    zones = run.LoadedZones.Select(zone =>
                        new WorkspaceZone(zone.LoadResult, zone.PhysicalPath, zone.IsTarget, zone.IsActive)
                        {
                            PeakDependencyContribution = zone.PeakContribution
                        }).ToArray();
                    graph = new(run.Requests.Select(request => new FastFileDependencyNode(request.PhysicalPath, request.Status, request.IsTarget)));
                    break;
                }
                default:
                    throw new NotSupportedException("The requested fastfile open mode is not supported.");
            }

            var target = zones.Single(zone => zone.IsTarget);
            var document = new FastFileDocument(request, target, captured ?? session.CaptureTargetProviders(target.LoadResult), pool);
            return new FastFileWorkspace(document, session, zones, profile, graph);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }
}

// Immutable view of one successfully loaded target and its ordered wire roots.
public sealed class FastFileDocument
{
    private readonly FastFileDocumentOpenRequest? open;
    private readonly WorkspaceZone? source;
    private readonly Dictionary<XAssetProviderId, int> editable = [];

    public bool IsBlank => source is null;
    public Guid DocumentId { get; } = Guid.NewGuid();
    public FastFileDocumentOpenRequest Request => open ?? throw Missing("open request");
    public string SourcePath => source?.PhysicalPath ?? throw Missing("source path");
    public LoadedXZone LoadedZone => source?.LoadResult ?? throw Missing("loaded zone");
    public ZoneLinkRequest InitialLinkRequest { get; }
    internal DbHeaderAuthoringMetadata InitialHeaderMetadata { get; }

    private static InvalidOperationException Missing(string what) => new($"A blank fastfile document has no {what}.");

    internal FastFileDocument(ZoneLinkRequest initialLinkRequest, DbHeaderAuthoringMetadata initialHeaderMetadata)
    {
        ArgumentNullException.ThrowIfNull(initialLinkRequest);
        ArgumentNullException.ThrowIfNull(initialHeaderMetadata);
        (InitialLinkRequest, InitialHeaderMetadata) = (initialLinkRequest, initialHeaderMetadata);
    }

    internal FastFileDocument(FastFileDocumentOpenRequest request, WorkspaceZone targetZone,
        IReadOnlyList<XAssetProviderContribution> providers, LinkAssetPool? preparedAssets = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(targetZone);
        ArgumentNullException.ThrowIfNull(providers);
        if (!targetZone.IsTarget)
            throw new ArgumentException("The document target must be marked as target.", nameof(targetZone));

        (open, source) = (request, targetZone);
        var zone = source.LoadResult;
        Lazy<LinkAssetPool> assets = preparedAssets is null ? new(() => zone.PrepareTargetProviders(providers)) : new(preparedAssets);
        InitialLinkRequest = new(assets, zone.FreezeLinkRoots(), zone.Header.LanguageMask, zone.Header.SelectedLanguageMask,
            zone.Context.ZoneScriptStrings.UnreferencedValues);
        InitialHeaderMetadata = DbHeaderAuthoringMetadata.FromHeader(zone.Header);

        var byKey = new Dictionary<AssetKey, int>();
        int index = 0;
        foreach (var provider in providers)
        {
            if (!provider.IsReferencePlaceholder && provider.AssetType is XAssetType.PhysPreset or XAssetType.PhysCollmap
                or XAssetType.XModelSurfs or XAssetType.Tracer or XAssetType.SndCurve or XAssetType.LoadedSound
                or XAssetType.VertexShader or XAssetType.PixelShader)
            {
                var key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(provider.AssetType),
                    LoadedZoneLinkExtensions.TargetProviderName(provider));
                if (!byKey.TryAdd(key, index)) byKey[key] = -1;
            }
            index++;
        }
        foreach (int i in byKey.Values)
            if (i >= 0) editable.Add(providers[i].Id, i);
    }

    internal int? TargetProviderIndex(XAssetProviderId id) => editable.TryGetValue(id, out var pos) ? pos : null;
    internal LinkAssetProvider TargetProviderAt(int index) => InitialLinkRequest.Assets.Providers[index];
}
