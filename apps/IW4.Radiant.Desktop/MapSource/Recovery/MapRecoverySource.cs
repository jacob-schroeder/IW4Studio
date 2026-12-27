using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Zone;
using IW4.Loaders.Database;
using IW4.Loaders.Database.Planning;
using IW4.Studio.Documents;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal sealed class MapRecoverySource
{
    internal string Name { get; }
    internal string WorldName { get; }
    internal LoadedXZone WorldZone { get; }
    internal GfxWorldAsset Gfx { get; }
    internal ClipMapAsset Clip { get; }
    internal ComWorldAsset Com { get; }
    internal MapEntsAsset Entities { get; }
    internal AddonMapEntsAsset? Mission { get; }
    internal bool IsMultiplayer => Clip.SerializedAssetType == XAssetType.ColMapMp;

    internal MapRecoverySource(FastFileWorkspace workspace, string? expectedGroup)
    {
        Mission = workspace.GetSingleTargetAsset<AddonMapEntsAsset>();
        WorldZone = workspace.LoadedZone;
        string? baseZone = null;
        string? missionName = null;
        if (Mission is not null)
        {
            missionName = ReadName(Mission.Name, "maps/", ".mapents");
            if (!DefaultSpZoneLoadPlanner.TryGetSpecOpsBaseZone(missionName, out baseZone) || baseZone is null)
                throw new InvalidDataException($"'{missionName}' has no Spec Ops base world.");
            WorldZone = workspace.FindActiveDependency(baseZone)?.LoadResult ??
                throw new InvalidDataException($"Spec Ops mission '{missionName}' requires the '{baseZone}' base fastfile.");
        }

        Gfx = WorldZone.GetSingleAsset<GfxWorldAsset>() ?? throw Missing("GfxMap");
        Clip = WorldZone.GetSingleAsset<ClipMapAsset>() ?? throw Missing("ColMap");
        Com = WorldZone.GetSingleAsset<ComWorldAsset>() ?? throw Missing("ComMap");
        Entities = WorldZone.GetSingleAsset<MapEntsAsset>() ?? Clip.MapEnts ?? throw Missing("MapEnts");
        WorldName = ReadName(Gfx.Name, IsMultiplayer ? "maps/mp/" : "maps/", ".d3dbsp");
        Name = missionName ?? WorldName;
        if (!Same(Gfx.Name, Clip.Name) || !Same(Gfx.Name, Com.Name) || !Same(Gfx.Name, Entities.Name) ||
            (Mission is not null && (IsMultiplayer || !Same(WorldName, baseZone))) ||
            (expectedGroup is not null && !Same(expectedGroup, Mission?.Name ?? Gfx.Name)))
            throw new InvalidDataException("The saved fastfile does not match the selected map or mission.");

        InvalidDataException Missing(string type) => new($"Zone '{WorldZone.Zone.Name}' has no {type} definition.");
    }

    private static string ReadName(string? asset, string prefix, string extension)
    {
        string path = Normalize(asset);
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported map asset '{asset}'.");
        string name = path[prefix.Length..^extension.Length];
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException($"Unsupported map name '{name}'.");
        return name;
    }

    private static bool Same(string? left, string? right) =>
        Normalize(left).Equals(Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? path) => path?.TrimStart(',').Replace('\\', '/') ?? "";
}
