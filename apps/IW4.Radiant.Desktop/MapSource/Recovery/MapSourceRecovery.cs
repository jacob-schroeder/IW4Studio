using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.ComWorld;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.MapEnts;
using IW4.Game.Zone;
using IW4.Studio.D3dbsp;
using IW4.Studio.Documents;
using IW4.Unlinker.D3dbsp;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class MapSourceRecovery
{
    internal static (string Raw, string Bsp)? FindProject(string mapPath)
    {
        var source = new FileInfo(mapPath).Directory;
        if (source?.Parent?.Parent is not { } project ||
            !source.Name.Equals("mp", StringComparison.OrdinalIgnoreCase) ||
            !source.Parent.Name.Equals("map_source", StringComparison.OrdinalIgnoreCase)) return null;
        string raw = Path.Combine(project.FullName, "raw");
        string bsp = LightingPath(raw, Path.GetFileNameWithoutExtension(mapPath));
        return File.Exists(bsp) ? (raw, bsp) : null;
    }

    private static string LightingDirectory(string raw) => Path.Combine(raw, "maps", "mp");
    private static string LightingPath(string raw, string name) => Path.Combine(LightingDirectory(raw), $"{name}.d3dbsp");

    internal static (string Path, MapDocument Document) Recover(string fastFile, string output,
        string? expectedGroup, Action<string> warning)
    {
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"Recovery destination '{destination}' already exists.");

        using var workspace = new FastFileDocumentService().OpenWithDefaultProfile(Path.GetFullPath(fastFile));
        var gfx = workspace.GetSingleTargetAsset<GfxWorldAsset>() ??
            throw new InvalidDataException("The fastfile has no GfxMap definition.");
        var clip = workspace.GetSingleTargetAsset<ClipMapAsset>() ??
            throw new InvalidDataException("The fastfile has no ColMap definition.");
        var com = workspace.GetSingleTargetAsset<ComWorldAsset>() ??
            throw new InvalidDataException("The fastfile has no ComMap definition.");
        var ents = workspace.GetSingleTargetAsset<MapEntsAsset>() ?? clip.MapEnts ??
            throw new InvalidDataException("The fastfile has no MapEnts definition.");

        string group = Normalize(gfx.Name);
        if (!group.StartsWith("maps/mp/", StringComparison.OrdinalIgnoreCase) ||
            !group.EndsWith(".d3dbsp", StringComparison.OrdinalIgnoreCase) ||
            !SameGroup(clip.Name) || !SameGroup(com.Name) || !SameGroup(ents.Name) ||
            (expectedGroup is not null && !SameGroup(expectedGroup)))
            throw new InvalidDataException("Recovery requires one matching multiplayer map group in the saved fastfile.");
        string name = Path.GetFileNameWithoutExtension(group);
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException($"Unsupported map name '{name}'.");

        var brushModels = new Dictionary<int, MapEntity>();
        var map = MapEntityRecovery.Recover(ents, gfx, com, clip, brushModels, warning);
        var brushes = new MapBrushRecovery(gfx);
        brushes.Recover(clip, map, brushModels, warning);
        MapEmitterRecovery.Recover(workspace, name, map, warning);

        string staging = $"{destination}.{Guid.NewGuid():N}.recovering";
        string relative = Path.Combine("map_source", "mp", $"{name}.map");
        Directory.CreateDirectory(staging);
        try
        {
            string raw = Path.Combine(staging, "raw");
            FastFileSourceExporter.ExportRecoveredAssets(workspace, raw, AssetReferences(map, gfx).Distinct(), warning);
            new MapSurfaceRecovery(gfx, brushes, new TerrainMaterialRecovery(raw)).Recover(clip, map, brushModels, warning);
            RecoveredMapLayers.Assign(map, brushes.SkyMaterials);
            Directory.CreateDirectory(Path.Combine(staging, "map_source", "mp"));
            MapFile.Write(map, Path.Combine(staging, relative));
            try
            {
                var bsp = D3dbspUnlinker.UnlinkLighting(gfx, clip, com);
                Directory.CreateDirectory(LightingDirectory(raw));
                bsp.Write(LightingPath(raw, name));
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or OverflowException)
            {
                warning($"Original baked lighting could not be recovered. {exception.Message}");
            }
            Directory.Move(staging, destination);
            return (Path.Combine(destination, relative), map);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }

        bool SameGroup(string? other) => group.Equals(Normalize(other), StringComparison.OrdinalIgnoreCase);
        static string Normalize(string? path) => path?.TrimStart(',').Replace('\\', '/') ?? "";
    }

    private static IEnumerable<(XAssetType Type, string Name)> AssetReferences(MapDocument map, GfxWorldAsset gfx)
    {
        foreach (var surface in gfx.Dpvs.Surfaces)
            if (surface.Material?.Info.Name is { Length: > 0 } material)
                yield return (XAssetType.Material, material.TrimStart(','));

        foreach (var entity in map.Entities)
        {
            if (entity.Properties.TryGetValue("model", out string? model) && model.Length > 0)
                yield return (XAssetType.XModel, model.TrimStart(','));
            if (entity.ClassName != "fx_origin") continue;
            if (entity.Properties.TryGetValue("fx", out string? effect))
                yield return (XAssetType.Fx, effect);
            if (entity.Properties.TryGetValue("soundalias", out string? sound))
                yield return (XAssetType.Sound, sound);
        }
    }
}
