using System.Numerics;
using System.Text;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Formats.RawFile;
using IW4.Game.Assets.RawFile;
using IW4.Game.Math;
using IW4.Loaders.Database;
using IW4.Render.SceneBuilding;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class MapEmitterRecovery
{
    internal static void Recover(LoadedXZone zone, string name, bool multiplayer, MapDocument document, Action<string> warning)
    {
        RawFileAsset[] scripts = zone.LoadedAssets
            .Select(row => row.Asset).OfType<RawFileAsset>().ToArray();
        RawFileAsset? placements = FindScript($"maps/createfx/{name}_fx.gsc");
        if (placements is null || !TryRead(placements, out string placementText)) return;

        string prefix = multiplayer ? "maps/mp/" : "maps/";
        RawFileAsset? registrations = FindScript($"{prefix}{name}_fx.gsc");
        if (!multiplayer) registrations ??= FindScript($"{prefix}{name}.gsc");
        string registrationText = "";
        if (registrations is not null) TryRead(registrations, out registrationText);
        IReadOnlyDictionary<string, string> effects = MapFxScriptReader.ReadRegistrations(registrationText, warning, multiplayer);
        int withoutEffect = 0, loops = 0;
        foreach (MapFxScriptPlacement placement in MapFxScriptReader.ReadPlacements(placementText, warning, multiplayer))
        {
            if (placement is { Kind: MapFxScriptKind.Exploder, EffectId: "No FX" })
            {
                withoutEffect++;
                continue;
            }
            if (placement.Origin is not { } origin)
            {
                warning($"CreateFX {(placement.IsLoopSound ? "loop-sound" : "effect")} {placement.Index} has no valid origin.");
                continue;
            }
            var entity = MapEntityRecovery.CreatePoint("fx_origin", ToVec3(origin));
            if (placement.Angles is { } angles)
                entity.Properties["angles"] = D3dbspMapEntsCodec.FormatVec3(ToVec3(angles));
            if (placement.IsLoopSound)
            {
                if (string.IsNullOrWhiteSpace(placement.SoundAlias))
                {
                    warning($"CreateFX loop-sound {placement.Index} has no sound alias.");
                    continue;
                }
                entity.Properties["is_sound"] = "1";
                entity.Properties["soundalias"] = placement.SoundAlias;
            }
            else
            {
                if (placement.EffectId is not { } effectId || !effects.TryGetValue(effectId, out string? asset) ||
                    placement.Angles is null || placement.DelaySeconds is not { } delay)
                {
                    warning($"CreateFX effect {placement.Index} has an unresolved registration or invalid angles or delay.");
                    continue;
                }
                entity.Properties["fx"] = asset;
                SetPlayback(entity, placement, name, delay, warning);
                if (placement.Kind == MapFxScriptKind.LoopEffect) loops++;
                if (placement.SoundAlias is not null)
                    warning($"CreateFX effect {placement.Index} includes an attached sound alias '{placement.SoundAlias}' outside Radiant's marker format.");
            }
            document.Entities.Add(entity);
        }
        if (withoutEffect != 0)
            warning($"Skipped {withoutEffect} scripted exploders with no visual effect in '{placements.Name}'.");
        if (loops != 0)
            warning($"Recovered {loops} looping effects as start markers. Their script intervals are retained as delay properties.");

        RawFileAsset? FindScript(string path) => scripts.SingleOrDefault(script => script.Name == path);

        bool TryRead(RawFileAsset script, out string text)
        {
            // Campaign CreateFX scripts exceed the MP client's fixed playback buffer.
            try
            {
                byte[] bytes = RawFileContentCodec.DecodeStrictSerializedContent(
                    script.Name ?? throw new InvalidDataException("Missing CreateFX script name."), script);
                text = Encoding.Latin1.GetString(bytes).TrimEnd('\0');
                if (text.Contains('\0')) throw new InvalidDataException("The script contains embedded nulls.");
                return true;
            }
            catch (InvalidDataException exception)
            {
                text = "";
                warning($"Could not decode '{script.Name}'. {exception.Message}");
                return false;
            }
        }
    }

    private static void SetPlayback(MapEntity entity, MapFxScriptPlacement placement, string name, float delay,
        Action<string> warning)
    {
        if (placement.Kind == MapFxScriptKind.Exploder)
        {
            // A group can trigger many placements. Radiant requires a unique
            // callable key per marker, so retain the original group separately.
            entity.Properties["fx_playback"] = "script";
            entity.Properties["fx_trigger_key"] = FormattableString.Invariant($"exploder_{name}_{placement.Index}");
            if (placement.Exploder is { } group) entity.Properties["exploder"] = group;
            if (placement.Flag is { } flag) entity.Properties["flag"] = flag;
        }

        // A trigger delay or repeat interval isn't a map-start delay.
        if (placement.Kind is MapFxScriptKind.Exploder or MapFxScriptKind.LoopEffect)
            entity.Properties["delay"] = D3dbspMapEntsCodec.FormatFloat(delay);
        else if (delay >= 0)
            entity.Properties["fx_start_delay"] = D3dbspMapEntsCodec.FormatFloat(delay);
        else if (delay != MapFxScriptReader.DefaultDelaySeconds)
            warning($"CreateFX effect {placement.Index} uses an unsupported negative delay. The marker uses the default.");
    }

    private static Vec3 ToVec3(Vector3 value) => new(value.X, value.Y, value.Z);
}
