using System.Numerics;
using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.RawFile;
using IW4.Game.Math;
using IW4.Render.EditorPreview;
using IW4.Render.SceneBuilding;
using IW4.Studio.Documents;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal static class MapEmitterRecovery
{
    internal static void Recover(FastFileWorkspace workspace, string name, MapDocument document, Action<string> warning)
    {
        RawFileAsset[] scripts = workspace.LoadedZone.LoadedAssets
            .Select(row => row.Asset).OfType<RawFileAsset>().ToArray();
        RawFileAsset? placements = scripts.SingleOrDefault(script => script.Name == $"maps/createfx/{name}_fx.gsc");
        if (placements is null) return;
        if (!TryRead(placements, out string placementText)) return;

        RawFileAsset? registrations = scripts.SingleOrDefault(script => script.Name == $"maps/mp/{name}_fx.gsc");
        string registrationText = "";
        if (registrations is not null) TryRead(registrations, out registrationText);
        IReadOnlyDictionary<string, string> effects = MapFxScriptReader.ReadRegistrations(registrationText, warning);
        foreach (MapFxScriptPlacement placement in MapFxScriptReader.ReadPlacements(placementText, warning))
        {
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
                if (delay >= 0)
                    entity.Properties["fx_start_delay"] = D3dbspMapEntsCodec.FormatFloat(delay);
                else if (delay != MapFxScriptReader.DefaultDelaySeconds)
                    warning($"CreateFX effect {placement.Index} uses an unsupported negative delay. The marker uses the default.");
                if (placement.SoundAlias is not null)
                    warning($"CreateFX effect {placement.Index} includes an attached sound alias '{placement.SoundAlias}' outside Radiant's marker format.");
            }
            document.Entities.Add(entity);
        }

        bool TryRead(RawFileAsset script, out string text)
        {
            if (MapRenderCanonicalRawFileTextDecoder.TryDecode(script, MapFxScriptReader.MaximumScriptBytes,
                out text, out _, out string error)) return true;
            warning($"Could not decode '{script.Name}'. {error}");
            return false;
        }
    }

    private static Vec3 ToVec3(Vector3 value) => new(value.X, value.Y, value.Z);
}
