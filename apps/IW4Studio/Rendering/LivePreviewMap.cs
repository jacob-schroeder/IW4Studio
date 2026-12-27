using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.MapEnts;
using IW4.Loaders.Database.Planning;
using IW4.Runtime.Assets;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering;

internal sealed record LivePreviewMap(string TargetName, WorkspaceZone? World, AddonMapEntsAsset? Mission)
{
    internal static LivePreviewMap? Find(FastFileWorkspace workspace)
    {
        if (workspace.ActiveZones.SingleOrDefault(zone => zone.IsTarget) is not { } target)
            return null;
        if (WorldName(target) is { } worldName)
            return new(worldName, target, null);

        // A scenario owns the starts, while its exact base zone owns the scene.
        // Other active dependencies can contain unrelated map assets.
        string name = target.LogicalZoneName;
        if (!DefaultSpZoneLoadPlanner.TryGetSpecOpsBaseZone(name, out string? baseName) ||
            string.IsNullOrEmpty(baseName))
            return null;

        string entityName = $"maps/{name}.mapents";
        var mission = target.LoadResult.LoadedAssets.Select(row => row.Asset).OfType<AddonMapEntsAsset>()
            .FirstOrDefault(asset => entityName.Equals(asset.Name, StringComparison.OrdinalIgnoreCase));
        if (mission is null)
            return null;

        string targetName = XAssetStableIdentity.NormalizeLookupName(entityName);
        if (workspace.FindActiveDependency(baseName) is { } world)
            return WorldName(world) == XAssetStableIdentity.NormalizeLookupName($"maps/{baseName}.d3dbsp")
                ? new(targetName, world, mission) : null;

        if (workspace.Document.Request.Mode is not Isolated || !DefaultSpZoneLoadPlanner.SupportsTarget(name))
            return null;
        string directory = DbZoneCatalog.ResolveDependencyDirectory(workspace.SourcePath);
        return File.Exists(Path.Combine(directory, baseName + ".ff")) ? new(targetName, null, mission) : null;
    }

    private static string? WorldName(WorkspaceZone zone)
    {
        string? name = null;
        int worlds = 0;
        int collisions = 0;
        foreach (var row in zone.LoadResult.LoadedAssets)
        {
            if (row.Asset is GfxWorldAsset) worlds++;
            else if (row.Asset is ClipMapAsset) collisions++;
            else continue;

            if (worlds > 1 || collisions > 1 || row.Asset.SerializedAssetName is not { } assetName)
                return null;
            string normalized = XAssetStableIdentity.NormalizeLookupName(assetName);
            if (name is not null && name != normalized)
                return null;
            name = normalized;
        }
        return name;
    }
}
