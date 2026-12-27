using IW4.Game.Assets.GfxMap;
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
        bool multiplayer = source?.Name.Equals("mp", StringComparison.OrdinalIgnoreCase) == true;
        var mapSource = multiplayer ? source?.Parent : source;
        if (mapSource?.Parent is not { } project ||
            !mapSource.Name.Equals("map_source", StringComparison.OrdinalIgnoreCase)) return null;
        string raw = Path.Combine(project.FullName, "raw");
        string bsp = Path.Combine(LightingDirectory(raw, multiplayer), Path.GetFileNameWithoutExtension(mapPath) + ".d3dbsp");
        return File.Exists(bsp) ? (raw, bsp) : null;
    }

    private static string LightingDirectory(string raw, bool multiplayer) =>
        Path.Combine(raw, "maps", multiplayer ? "mp" : "");

    internal static (string Path, MapDocument Document) Recover(string fastFile, string output,
        string? expectedGroup, Action<string> warning)
    {
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"Recovery destination '{destination}' already exists.");

        using var workspace = new FastFileDocumentService().OpenWithDefaultProfile(Path.GetFullPath(fastFile));
        var source = new MapRecoverySource(workspace, expectedGroup);
        var gfx = source.Gfx;
        var clip = source.Clip;
        var brushModels = new Dictionary<int, MapEntity>();
        var map = MapEntityRecovery.Recover(source.Entities, gfx, source.Com, clip, brushModels, warning);
        MapEmitterRecovery.Recover(source.WorldZone, source.WorldName, source.IsMultiplayer, map, warning);
        int missionStart = map.Entities.Count;
        if (source.Mission is { } mission)
        {
            MapEntityRecovery.AppendMission(map, mission, brushModels, warning);
            MapEmitterRecovery.Recover(workspace.LoadedZone, source.Name, false, map, warning);
        }

        var brushes = new MapBrushRecovery(gfx);
        brushes.Recover(clip, map, brushModels, warning);

        string staging = $"{destination}.{Guid.NewGuid():N}.recovering";
        string directory = Path.Combine("map_source", source.IsMultiplayer ? "mp" : "");
        string relative = Path.Combine(directory, $"{source.Name}.map");
        Directory.CreateDirectory(staging);
        try
        {
            string raw = Path.Combine(staging, "raw");
            FastFileSourceExporter.ExportRecoveredAssets(workspace, raw, AssetReferences(map, gfx).Distinct(), warning);
            new MapSurfaceRecovery(gfx, brushes, new TerrainMaterialRecovery(raw)).Recover(clip, map, brushModels, warning);
            RecoveredMapLayers.Assign(map, brushes.SkyMaterials, missionStart);
            Directory.CreateDirectory(Path.Combine(staging, directory));
            MapFile.Write(map, Path.Combine(staging, relative));
            try
            {
                var bsp = D3dbspUnlinker.UnlinkLighting(gfx, clip, source.Com);
                string lighting = LightingDirectory(raw, source.IsMultiplayer);
                Directory.CreateDirectory(lighting);
                bsp.Write(Path.Combine(lighting, $"{source.Name}.d3dbsp"));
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
