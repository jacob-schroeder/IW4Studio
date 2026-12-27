using System.Numerics;
using System.Text.RegularExpressions;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Sound;
using IW4.Game.Zone;
using IW4.Render.Assets;
using IW4.Render.Collision;
using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Geometry;
using IW4.Render.Lighting;
using IW4.Render.Materials;
using static IW4.Render.Lighting.ModelLightingAtlasLayout;
using IW4.Runtime.Assets.Images;

namespace IW4.Render.SceneBuilding;

internal static class MapFxSceneBuilder
{
    private static readonly Regex AmbientPlay = new(
        "\\bambientPlay\\s*\\(\\s*\"(?<alias>[^\"]+)\"\\s*[,)]",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static IReadOnlyList<MapSoundSource> DiscoverAmbient(GfxWorldAsset world,
        RenderAssetSource source, RenderAssetLookup lookup, long revision)
    {
        string name = MapFxScriptReader.MapName(world.Name);
        if (name.Length == 0 || !lookup.TryResolveCanonicalRawFile($"maps/mp/{name}.gsc", revision,
                out RawFileAsset? mainFile)) return [];
        if (!MapRenderCanonicalRawFileTextDecoder.TryDecode(mainFile, MapFxScriptReader.MaximumScriptBytes,
                out string script, out _, out _)) return [];

        var sounds = new List<MapSoundSource>();
        foreach (string raw in script.Split('\n'))
        {
            string line = raw.Split("//", 2, StringSplitOptions.None)[0];
            foreach (Match match in AmbientPlay.Matches(line))
            {
                string alias = match.Groups["alias"].Value;
                if (!source.AssetPool.TryResolve(XAssetType.Sound, alias, out SoundAliasListAsset? loaded) ||
                    loaded is null) continue;
                sounds.Add(new MapSoundSource(alias, null));
            }
        }
        if (!lookup.HasCanonicalAssetPoolRevision(revision))
            throw new InvalidOperationException("The canonical asset pool changed while reading map audio.");
        return sounds.ToArray();
    }

    internal static MapFxScene? Build(GfxWorldAsset world, IReadOnlyList<MapRenderTexturedBatch> surfaces,
        Lazy<MapCollisionWorld>? worldCollision, RenderAssetSource source,
        IGfxImagePayloadResolver images, RenderAssetLookup lookup, OutdoorLookup? outdoor, long revision,
        int lightingLimit, Func<byte, MapRenderWorldMaterialSamplerBinding> resolveProbe)
    {
        string name = MapFxScriptReader.MapName(world.Name);
        if (name.Length == 0) return null;

        string registrationsName = $"maps/mp/{name}_fx.gsc";
        string placementsName = $"maps/createfx/{name}_fx.gsc";
        if (!lookup.TryResolveCanonicalRawFile(placementsName, revision, out RawFileAsset? placementsFile))
            return null;
        string registrationsText = string.Empty;
        if (lookup.TryResolveCanonicalRawFile(registrationsName, revision, out RawFileAsset? registrationsFile) &&
            !MapRenderCanonicalRawFileTextDecoder.TryDecode(registrationsFile, MapFxScriptReader.MaximumScriptBytes,
                out registrationsText, out _, out string registrationError))
            throw new InvalidDataException($"Map FX registration script cannot be decoded: {registrationError}");
        if (!MapRenderCanonicalRawFileTextDecoder.TryDecode(placementsFile, MapFxScriptReader.MaximumScriptBytes,
                out string placementsText, out _, out string placementError))
            throw new InvalidDataException($"Map FX placement script cannot be decoded: {placementError}");

        var diagnostics = new List<string>();
        var names = MapFxScriptReader.ReadRegistrations(registrationsText, diagnostics.Add);

        var markWorld = new Lazy<FxMarkWorld>(() => new FxMarkWorld(world, surfaces));
        var definitions = new Dictionary<string, (FxSpritePreview Preview, bool NeedsLighting)>(StringComparer.Ordinal);
        var placements = new List<MapFxPlacement>();
        var loopSounds = new List<MapSoundSource>();
        int sourceIndex = 0;
        int loopSoundCount = 0;
        foreach (MapFxScriptPlacement placement in MapFxScriptReader.ReadPlacements(placementsText, diagnostics.Add))
        {
            string? soundAlias = placement.SoundAlias;
            if (placement.IsLoopSound)
            {
                loopSoundCount++;
                if (placement.Origin is not { } soundOrigin || string.IsNullOrWhiteSpace(soundAlias) ||
                    !source.AssetPool.TryResolve(XAssetType.Sound, soundAlias,
                        out SoundAliasListAsset? loaded) || loaded is null)
                    diagnostics.Add($"Loop-sound placement {placement.Index} has no loaded alias or valid origin.");
                else
                    loopSounds.Add(new MapSoundSource(soundAlias, soundOrigin));
                continue;
            }
            sourceIndex++;
            int index = placement.Index;
            if (placement.EffectId is not { } fxid || placement.Origin is not { } origin ||
                placement.Angles is not { } angles || placement.DelaySeconds is not { } delay)
            {
                diagnostics.Add($"FX placement {index} has an invalid fxid, origin, angles, or delay.");
                continue;
            }
            if (!names.TryGetValue(fxid, out string? asset))
            {
                diagnostics.Add($"FX placement {index} has unresolved ID '{fxid}'.");
                continue;
            }
            if (soundAlias is not null &&
                (!source.AssetPool.TryResolve(XAssetType.Sound, soundAlias,
                    out SoundAliasListAsset? placedAlias) || placedAlias is null))
            {
                diagnostics.Add($"FX placement {index} has no loaded sound alias '{soundAlias}'.");
                soundAlias = null;
            }
            if (!definitions.TryGetValue(asset, out var definition))
            {
                if (!source.AssetPool.TryResolve(XAssetType.Fx, asset, out FxEffectDefAsset? effect) || effect is null)
                {
                    diagnostics.Add($"FX placement {index} has no loaded definition '{asset}'.");
                    continue;
                }
                try
                {
                    FxSpritePreview prototype = FxSpritePreview.Load(effect, source.AssetPool, markWorld: markWorld);
                    definition = (prototype, (effect.Flags & FxEffectFlags.NeedsLighting) != 0);
                    definitions.Add(asset, definition);
                    if (!string.IsNullOrEmpty(prototype.Notice))
                        diagnostics.Add($"FX definition '{asset}': {prototype.Notice}");
                    if (!prototype.HasDrawableElements && !prototype.HasLights && !prototype.HasSounds)
                        diagnostics.Add($"FX definition '{asset}' has no drawable or audible elements.");
                }
                catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
                {
                    diagnostics.Add($"FX definition '{asset}' is invalid: {exception.Message}");
                    continue;
                }
            }
            Vector3 lighting = definition.NeedsLighting
                ? SampleSpawnLighting(world, origin) : Vector3.One;
            if (!definition.Preview.HasDrawableElements && !definition.Preview.HasLights &&
                !definition.Preview.HasSounds && soundAlias is null)
                diagnostics.Add($"FX placement {index} ('{fxid}') has no drawable or audible elements.");
            placements.Add(new MapFxPlacement(index, origin, Axis(angles), (int)(delay * 1000f),
                lighting, definition.Preview) { SoundAlias = soundAlias });
        }
        if (!lookup.HasCanonicalAssetPoolRevision(revision))
            throw new InvalidOperationException("The canonical asset pool changed while building map FX.");
        FxMarkWorld? receivers = markWorld.IsValueCreated ? markWorld.Value : null;
        var materials = FxMaterialSceneBuilder.Build(
            placements.SelectMany(placement => placement.Definition.Materials).Distinct(StringComparer.Ordinal).ToArray(),
            source, images, outdoor: outdoor, markWorld: receivers);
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
        var tiles = PrepareLighting(world, placements, lit, reflective, lightingLimit, resolveProbe, diagnostics);
        MapCollisionWorld? collision = null;
        if (definitions.Values.Any(item => item.Preview.NeedsCollision))
        {
            if (worldCollision is null)
                diagnostics.Add("Particle collision is unavailable because this map has no loaded ClipMap.");
            else
                collision = worldCollision.Value;
        }
        return new MapFxScene(names.Count, sourceIndex, loopSoundCount,
            placements.ToArray(), loopSounds.ToArray(), collision, materials, lit, tiles, diagnostics.ToArray())
        {
            MarkLightmaps = receivers?.Lightmaps,
            SoundPlacements = placements.Where(placement =>
                placement.SoundAlias is not null || placement.Definition.HasSounds).ToArray()
        };
    }

    private static PinnedModelLightingTiles PrepareLighting(GfxWorldAsset world, List<MapFxPlacement> placements,
        HashSet<string> lit, HashSet<string> reflective, int lightingLimit,
        Func<byte, MapRenderWorldMaterialSamplerBinding> resolveProbe, List<string> diagnostics)
    {
        int count = lit.Count == 0 ? 0 : placements.Count(placement => lit.Overlaps(placement.Definition.Materials));
        var tiles = new PinnedModelLightingTiles(count, lightingLimit);
        if (count == 0) return tiles;
        var probes = new Dictionary<byte, MapRenderWorldMaterialSamplerBinding>();
        Span<byte> blended = stackalloc byte[GfxLightGridColors.SerializedSize];
        int index = 0;
        for (int i = 0; i < placements.Count; i++)
        {
            MapFxPlacement placement = placements[i];
            if (!lit.Overlaps(placement.Definition.Materials)) continue;
            if (index == tiles.Count)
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
            Vector4 ambient = tiles.Sample(world.LightGrid, placement.Origin, 0, blended, index++, out var coordinates);
            placements[i] = placement with { Lighting = new MapFxLighting(coordinates, ambient, reflection) };
        }
        return tiles;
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
