using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Linker.Linking;
using IW4.Loaders.Database;

namespace IW4.Studio.Documents.Memory;

/// <summary>Each root owns the persistent storage first allocated while processing its row.</summary>
public sealed class ZoneMemoryBreakdown
{
    public XFile Layout { get; }
    public IReadOnlyList<(LinkRoot Root, Ps3ZoneMemory Memory)> Assets { get; }

    private ZoneMemoryBreakdown(XFile layout, List<(LinkRoot, Ps3ZoneMemory)> assets)
    {
        Layout = layout;
        Assets = assets.AsReadOnly();
    }

    internal static ZoneMemoryBreakdown FromLoaded(LoadedXZone zone, IReadOnlyList<LinkRoot> roots)
    {
        var assets = new List<(LinkRoot, Ps3ZoneMemory)>(roots.Count);
        foreach (var row in zone.LoadedAssets)
        {
            if (row.PersistentMemory != default)
                assets.Add((roots[row.Index], row.PersistentMemory));
        }
        return new(zone.XFile, assets);
    }

    internal static (ZoneLinkResult Link, ZoneMemoryBreakdown? Memory) LinkAndMeasure(ZoneLinker linker,
        ZoneLinkRequest request, bool projectDependencyRootOrder, CancellationToken cancellationToken)
    {
        var assets = new List<(LinkRoot, Ps3ZoneMemory)>(request.Roots.Count);
        ZoneLinkResult link = linker.Link(request, (root, memory) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (memory != default) assets.Add((root, memory));
        }, projectDependencyRootOrder);
        return (link, link.XFile is null ? null : new ZoneMemoryBreakdown(link.XFile, assets));
    }
}
