using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Render.Assets;
using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Lighting;
using IW4.Render.Materials;
using static IW4.Render.Lighting.ModelLightingAtlasLayout;
using IW4.Runtime.Assets.Images;

namespace IW4.Render.SceneBuilding;

// default_mp.elf 0x3B17C-0x3B784 reads these two generated RawFiles on the client.
internal static class MapFxSceneBuilder
{
    private const int MaximumScriptBytes = 0x18000;
    private const int DefaultDelayMilliseconds = -15_000;
    private static readonly Regex Registration = new(
        "level\\._effect\\s*\\[\\s*\"(?<id>[^\"]+)\"\\s*\\]\\s*=\\s*loadfx\\s*\\(\\s*\"(?<asset>[^\"]+)\"",
        RegexOptions.CultureInvariant);
    private static readonly Regex Start = new(
        "\\bcreate(?<kind>OneshotEffect|LoopSound)\\s*\\(", RegexOptions.CultureInvariant);
    private static readonly Regex Field = new(
        "\\bent\\.v\\s*\\[\\s*\"(?<key>[^\"]+)\"\\s*\\]\\s*=\\s*(?<value>[^;]+);",
        RegexOptions.CultureInvariant);

    internal static MapFxScene? Build(GfxWorldAsset world, ClipMapAsset? clipMap, RenderAssetSource source,
        IGfxImagePayloadResolver images, RenderAssetLookup lookup, OutdoorLookup? outdoor, long revision,
        Func<byte, MapRenderWorldMaterialSamplerBinding> resolveProbe)
    {
        string? mapIdentity = world.Name;
        string name = mapIdentity?.Replace('\\', '/').Split('/').LastOrDefault() ?? string.Empty;
        int extension = name.IndexOf('.');
        if (extension >= 0) name = name[..extension];
        if (!name.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) ||
            name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            return null;

        string registrationsName = $"maps/mp/{name}_fx.gsc";
        string placementsName = $"maps/createfx/{name}_fx.gsc";
        if (!lookup.TryResolveCanonicalRawFile(registrationsName, revision, out RawFileAsset? registrationsFile) ||
            !lookup.TryResolveCanonicalRawFile(placementsName, revision, out RawFileAsset? placementsFile))
            return null;
        if (!MapRenderCanonicalRawFileTextDecoder.TryDecode(registrationsFile, MaximumScriptBytes,
                out string registrationsText, out _, out string registrationError))
            throw new InvalidDataException($"Map FX registration script cannot be decoded: {registrationError}");
        if (!MapRenderCanonicalRawFileTextDecoder.TryDecode(placementsFile, MaximumScriptBytes,
                out string placementsText, out _, out string placementError))
            throw new InvalidDataException($"Map FX placement script cannot be decoded: {placementError}");

        var diagnostics = new List<string>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Registration.Matches(registrationsText))
        {
            string id = match.Groups["id"].Value;
            string asset = match.Groups["asset"].Value;
            if (!names.ContainsKey(id) && names.Count == 32)
            {
                diagnostics.Add($"FX registration '{id}' exceeds the native 32-entry limit.");
                continue;
            }
            if (names.TryGetValue(id, out string? previous) && previous != asset)
                diagnostics.Add($"FX registration '{id}' is remapped from '{previous}' to '{asset}'.");
            names[id] = asset;
        }

        var definitions = new Dictionary<string, (FxSpritePreview Preview, bool NeedsLighting)>(StringComparer.Ordinal);
        var placements = new List<MapFxPlacement>();
        string? kind = null;
        string? fxid = null;
        Vector3? origin = null;
        Vector3? angles = null;
        int delay = DefaultDelayMilliseconds;
        bool delayValid = true;
        int sourceIndex = 0;
        int loopSoundCount = 0;
        void Finish()
        {
            if (kind != "OneshotEffect") return;
            int index = sourceIndex++;
            if (fxid is null || origin is null || angles is null || !delayValid)
            {
                diagnostics.Add($"FX placement {index} has an invalid fxid, origin, angles, or delay.");
                return;
            }
            if (!names.TryGetValue(fxid, out string? asset))
            {
                diagnostics.Add($"FX placement {index} has unresolved ID '{fxid}'.");
                return;
            }
            if (!definitions.TryGetValue(asset, out var definition))
            {
                if (!source.AssetPool.TryResolve(XAssetType.Fx, asset, out FxEffectDefAsset? effect) || effect is null)
                {
                    diagnostics.Add($"FX placement {index} has no loaded definition '{asset}'.");
                    return;
                }
                try
                {
                    FxSpritePreview prototype = FxSpritePreview.Load(effect, Vector3.Zero, Matrix4x4.Identity,
                        child => source.AssetPool.TryResolve(XAssetType.Fx, child, out FxEffectDefAsset? nested) && nested is not null
                            ? nested : throw new InvalidDataException($"FX child '{child}' is unavailable."),
                        model => source.AssetPool.TryResolve(XAssetType.XModel, model, out XModelAsset? loaded) && loaded is not null
                            ? FxModelPreviewGeometry.FromModel(loaded)
                            : throw new InvalidDataException($"FX model '{model}' is unavailable."));
                    definition = (prototype, (effect.Flags & FxEffectFlags.NeedsLighting) != 0);
                    definitions.Add(asset, definition);
                    if (!string.IsNullOrEmpty(prototype.Notice))
                        diagnostics.Add($"FX definition '{asset}': {prototype.Notice}");
                    if (!prototype.HasDrawableElements && !prototype.HasLights)
                        diagnostics.Add($"FX definition '{asset}' has no drawable elements.");
                }
                catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
                {
                    diagnostics.Add($"FX definition '{asset}' is invalid: {exception.Message}");
                    return;
                }
            }
            Vector3 lighting = definition.NeedsLighting
                ? SampleSpawnLighting(world, origin.Value) : Vector3.One;
            if (!definition.Preview.HasDrawableElements && !definition.Preview.HasLights)
                diagnostics.Add($"FX placement {index} ('{fxid}') has no drawable elements.");
            placements.Add(new MapFxPlacement(index, origin.Value,
                Axis(angles.Value), delay, lighting, definition.Preview));
        }

        foreach (string raw in placementsText.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            Match start = Start.Match(line);
            if (start.Success)
            {
                Finish();
                kind = start.Groups["kind"].Value;
                if (kind == "LoopSound") loopSoundCount++;
                fxid = null;
                origin = null;
                angles = null;
                delay = DefaultDelayMilliseconds;
                delayValid = true;
                continue;
            }
            if (kind is null) continue;
            Match field = Field.Match(line);
            if (!field.Success) continue;
            string value = field.Groups["value"].Value.Trim();
            switch (field.Groups["key"].Value)
            {
                case "fxid":
                    fxid = value.Length >= 2 && value[0] == '"' && value[^1] == '"'
                        ? value[1..^1] : null;
                    break;
                case "origin":
                    if (TryVector(value, out Vector3 position)) origin = position;
                    break;
                case "angles":
                    if (TryVector(value, out Vector3 direction)) angles = direction;
                    break;
                case "delay":
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) &&
                        float.IsFinite(seconds) && seconds * 1000f is >= int.MinValue and <= int.MaxValue)
                        delay = (int)(seconds * 1000f);
                    else
                    {
                        delayValid = false;
                        diagnostics.Add($"FX placement {sourceIndex} has invalid delay '{value}'.");
                    }
                    break;
            }
        }
        Finish();
        if (!lookup.HasCanonicalAssetPoolRevision(revision))
            throw new InvalidOperationException("The canonical asset pool changed while building map FX.");
        var materials = FxMaterialSceneBuilder.Build(
            placements.SelectMany(placement => placement.Definition.Materials).Distinct(StringComparer.Ordinal).ToArray(),
            source, images, outdoor: outdoor);
        diagnostics.AddRange(materials.Diagnostics);
        var lit = new HashSet<string>(StringComparer.Ordinal);
        var reflective = new HashSet<string>(StringComparer.Ordinal);
        foreach (var surface in materials.Lods[0].Surfaces)
        {
            if (!surface.AuthoredGroupReady) continue;
            foreach (var pass in surface.AuthoredPasses)
            {
                if (pass.MaterialSamplers.Any(binding =>
                        binding.ExternalResourceIdentity == XModelRenderAuthoredPass.ViewerReflectionProbeResourceIdentity))
                    reflective.Add(surface.MaterialName);
                if (pass.ShaderExecution.ConstantDestinations.Any(row => row.CodeConstantSourceRow is
                        FrameDirectCodeConstants.StaticModelBaseLightingCoordsRowIndex or
                        FrameDirectCodeConstants.StaticModelLightProbeAmbientRowIndex))
                    lit.Add(surface.MaterialName);
            }
        }
        lit.UnionWith(reflective);
        byte[] tiles = PrepareLighting(world, placements, lit, reflective, resolveProbe, diagnostics);
        FxCollisionWorld? collision = null;
        if (definitions.Values.Any(item => item.Preview.NeedsCollision))
        {
            if (clipMap is null)
                diagnostics.Add("Particle collision is unavailable because this map has no loaded ClipMap.");
            else
                collision = new FxCollisionWorld(clipMap);
        }
        return new MapFxScene(names.Count, sourceIndex, loopSoundCount,
            placements.ToArray(), collision, materials, lit, tiles, diagnostics.ToArray());
    }

    private static byte[] PrepareLighting(GfxWorldAsset world, List<MapFxPlacement> placements,
        HashSet<string> lit, HashSet<string> reflective,
        Func<byte, MapRenderWorldMaterialSamplerBinding> resolveProbe, List<string> diagnostics)
    {
        if (lit.Count == 0) return [];
        int count = placements.Count(placement => lit.Overlaps(placement.Definition.Materials));
        var tiles = new byte[Math.Min(count, StaticEntryCapacity - 1) * TileByteCount];
        var probes = new Dictionary<byte, MapRenderWorldMaterialSamplerBinding>();
        Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];
        int index = 0;
        for (int i = 0; i < placements.Count; i++)
        {
            MapFxPlacement placement = placements[i];
            if (!lit.Overlaps(placement.Definition.Materials)) continue;
            if (index == tiles.Length / TileByteCount)
            {
                diagnostics.Add($"FX placement {placement.SourceIndex} exceeds the model lighting atlas capacity.");
                continue;
            }

            MapRenderWorldMaterialSamplerBinding? reflection = null;
            if (reflective.Overlaps(placement.Definition.Materials))
            {
                byte probe = PreparedDynamicEntities.NearestProbe(world.WorldDraw.ReflectionProbeOrigins, placement.Origin);
                if (!probes.TryGetValue(probe, out reflection))
                    probes.Add(probe, reflection = resolveProbe(probe));
            }
            // Map playback samples the light grid at the emitter, as for the spawn color.
            Vector4 ambient = MapRenderStaticModelLightingAtlasBuilder.SampleGridTile(
                world.LightGrid, placement.Origin, 0, blended, tiles, index);
            Vector4 coordinates = EntryCoordinates(StaticEntryCapacity - tiles.Length / TileByteCount + index++);
            placements[i] = placement with { Lighting = new MapFxLighting(coordinates, ambient, reflection) };
        }
        return tiles;
    }

    private static bool TryVector(string text, out Vector3 value)
    {
        value = default;
        if (text.Length < 5 || text[0] != '(' || text[^1] != ')') return false;
        string[] fields = text[1..^1].Split(',');
        if (fields.Length != 3 ||
            !float.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
        value = new Vector3(x, y, z);
        return true;
    }

    private static Matrix4x4 Axis(Vector3 angles)
    {
        float pitch = angles.X * MathF.PI / 180f;
        float yaw = angles.Y * MathF.PI / 180f;
        float roll = angles.Z * MathF.PI / 180f;
        float sp = MathF.Sin(pitch), cp = MathF.Cos(pitch);
        float sy = MathF.Sin(yaw), cy = MathF.Cos(yaw);
        float sr = MathF.Sin(roll), cr = MathF.Cos(roll);
        return new Matrix4x4(
            cp * cy, cp * sy, -sp, 0,
            sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp, 0,
            cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp, 0,
            0, 0, 0, 1);
    }

    private static Vector3 SampleSpawnLighting(GfxWorldAsset world, Vector3 origin)
    {
        // default_mp.elf 0x15AF68 samples RGB at spawn. The shared light-grid
        // interpolation is recovered; its ambient reduction is the closest
        // available projection of the renderer's three returned bytes.
        if (world.LightGrid.Colors.Count == 0) return Vector3.One;
        Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];
        var tile = new byte[TileByteCount];
        MapRenderStaticModelLightingAtlasBuilder.SampleGridTile(
            world.LightGrid, origin, 0, blended, tile, 0);
        GfxColor rgb = MapRenderStaticModelLightingAtlasBuilder.ReduceLightProbeAmbientColor(blended, 255);
        return new Vector3(rgb.Red, rgb.Green, rgb.Blue) / 255f;
    }
}
