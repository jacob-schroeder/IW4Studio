using IW4.Formats.Codecs.D3dbsp;
using System.Numerics;
using IW4.Game.Assets.MapEnts;
using IW4.Render.Geometry;

namespace IW4.Render.EditorPreview;

internal readonly struct MapRenderCampaignView(MapEntsAsset? entities, Vector3? eye)
{
    internal bool IsAboveWater()
    {
        if (eye is not { } position || entities is null)
            return false;
        var marker = ReadEntities(entities).FirstOrDefault(entity =>
            string.Equals(entity.GetValueOrDefault("targetname"), "org_water_level", StringComparison.OrdinalIgnoreCase));
        return marker is not null && position.Z >= Origin(marker).Z;
    }

    // maps/_load.gsc applies script_visionset on touch. Only use a trigger
    // containing the opening eye and show the settled target of its fade.
    internal string? FindVision()
    {
        const string visionTrigger = "trigger_multiple_visionset";
        if (eye is not { } position ||
            entities?.EntityString?.Contains(visionTrigger, StringComparison.OrdinalIgnoreCase) != true)
            return null;

        string? selected = null;
        foreach (var entity in ReadEntities(entities))
        {
            if (!string.Equals(entity.GetValueOrDefault("classname"), visionTrigger, StringComparison.OrdinalIgnoreCase) ||
                !entity.TryGetValue("model", out string? model))
                continue;
            int index = D3dbspMapEntsCodec.ParseMapTriggerReference(model);
            Vector3 local = position - Origin(entity);
            if (!MapRenderTriggerVolume.Read(entities.Trigger, index).Any(volume => volume.Contains(local)))
                continue;
            if (!MapRenderCreateArtLexer.TryCanonicalName(entity.GetValueOrDefault("script_visionset"), out string name))
                throw new InvalidDataException($"Vision trigger '{model}' at the opening camera has no valid vision name.");
            if (selected is not null && selected != name)
                throw new InvalidDataException("Overlapping triggers select conflicting visions at the opening camera.");
            selected = name;
        }
        return selected;
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> ReadEntities(MapEntsAsset mapEnts) =>
        D3dbspMapEntsCodec.DecodeEntities(mapEnts.EntityStringBytes as byte[] ?? mapEnts.EntityStringBytes.ToArray());

    private static Vector3 Origin(IReadOnlyDictionary<string, string> entity)
    {
        if (!entity.TryGetValue("origin", out string? value))
            throw new InvalidDataException("Campaign vision entity has no origin.");
        var origin = D3dbspMapEntsCodec.ParseVec3(value, "campaign vision origin");
        return new(origin.X, origin.Y, origin.Z);
    }
}
