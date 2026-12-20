using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Codecs.GfxMap;
using IW4.Game.Assets.Image;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Sound;
using IW4.Game.Assets.TechniqueSet;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using IW4.Studio.Documents;
using MapConverter.Game.IW4.PC.Rules;
using static MapConverter.Game.IW4.PS3.Conversion.Ps3MapPackage;

namespace MapConverter.Game.IW4.PC.Conversion;

internal static class Iw4PcNativeAssets
{
    internal static LinkAssetPool Resolve(LinkAssetPool pool, string[] donors, List<BaseAsset> assets,
        HashSet<AssetKey> nativeRoots, string[] runtimeAliases, List<string> warnings, CancellationToken token)
    {
        var materials = assets.OfType<MaterialAsset>().Where(m => !IsExternal(m))
            .GroupBy(m => AssetKey.FromDefinition(m.TechniqueSet ??
                throw new InvalidDataException($"Material '{m.Info.Name}' has no technique set.")))
            .ToDictionary(g => g.Key, g => g.ToArray());
        var images = assets.OfType<GfxImageAsset>().Where(IsExternal).Select(AssetKey.FromDefinition).ToHashSet();
        assets.RemoveAll(a => a is MaterialTechniqueSetAsset || a is GfxImageAsset && IsExternal(a));

        // Resolve full PS3 passes before choosing a set for all of its PC materials.
        var choices = materials.Keys.ToDictionary(key => key, key => Iw4PcMaterialRules.TechniqueNames(key.NormalizedName)
            .Select(name => AssetKey.FromWireName(key.Family, name)).ToArray());
        var wanted = choices.Values.SelectMany(keys => keys).Concat(images).ToHashSet();
        var provided = pool.Providers.Where(p => !p.IsReferencePlaceholder).Select(p => p.Key).ToHashSet();
        wanted.ExceptWith(provided);
        var resident = new HashSet<AssetKey>();
        var missingSounds = runtimeAliases.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownSounds = assets.OfType<SoundAliasListAsset>().Where(a => !IsExternal(a))
            .Select(a => a.AliasName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        missingSounds.RemoveWhere(knownSounds.Contains);
        var streamedImages = new Dictionary<string, GfxImageAsset>(StringComparer.OrdinalIgnoreCase);
        var nativeSets = materials.Values.SelectMany(group => group).Select(m => m.TechniqueSet)
            .OfType<MaterialTechniqueSetAsset>()
            .Where(set => set.TechniqueSlots.Count != 0 && provided.Contains(AssetKey.FromDefinition(set)))
            .DistinctBy(AssetKey.FromDefinition).ToDictionary(AssetKey.FromDefinition);
        foreach (string path in donors)
        {
            if (wanted.Count == 0 && missingSounds.Count == 0) break;
            token.ThrowIfCancellationRequested();
            bool shared = Path.GetFileName(path) is "code_post_gfx_mp.ff" or "common_mp.ff";
            if (shared)
            {
                using var session = new DbLoadSession();
                var zone = session.DB_LoadXZone(path, captureZoneObject: false);
                foreach (var slot in zone.Context.AssetPool.Slots)
                {
                    if (missingSounds.Count != 0 &&
                        slot.CanonicalAsset is SoundAliasListAsset { Count: > 0, AliasName: { } name })
                    {
                        knownSounds.Add(name);
                        missingSounds.Remove(name);
                    }
                    Collect(slot.CanonicalAsset, resident);
                }
                continue;
            }

            using var workspace = new FastFileDocumentService().Open(new FastFileDocumentOpenRequest(path, Isolated.Instance));
            var selected = new HashSet<AssetKey>();
            foreach (var slot in workspace.LoadedZone.Context.AssetPool.Slots)
                Collect(slot.CanonicalAsset, selected);
            if (missingSounds.Count != 0 && Path.GetFileName(path).StartsWith("mp_", StringComparison.Ordinal))
                CollectSounds(workspace, selected);
            if (selected.Count == 0) continue;
            LinkAssetPool native = workspace.InitialLinkRequest.Assets;
            foreach (var provider in native.Providers)
            {
                if (provider.SerializedType is not (XAssetType.Techset or XAssetType.Sound) ||
                    !selected.Contains(provider.Key)) continue;
                foreach (var (type, name, _, _) in provider.CaptureNativeDependencies(token))
                {
                    var key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name);
                    if (!provided.Contains(key)) selected.Add(key);
                }
            }
            pool = pool.WithHighestPrecedencePool(native.ForKeys(selected));
            provided.UnionWith(selected);
        }
        if (missingSounds.Count != 0)
            throw new InvalidDataException("Missing PS3 multiplayer sound aliases: " +
                string.Join(", ", missingSounds.Order(StringComparer.Ordinal)));

        // The PC world only stores bounds. PS3 also needs per-surface streaming
        // weights, including the dimensions of images supplied by stock fastfiles.
        var world = assets.OfType<GfxWorldAsset>().Single();
        var draw = world.WorldDraw;
        var bounds = world.Dpvs.SurfaceBounds.ToArray();
        D3dbspGfxCodec.SetStreamingWeights(world.Dpvs.Surfaces.ToArray(), bounds,
            draw.VertexData.PackedVertices.ToArray(), draw.VertexLayerData.PackedLayerData.ToArray(),
            checked((int)draw.VertexCount * WorldVertexCodec.LayerStride), draw.Indices,
            _ => null, name => streamedImages.GetValueOrDefault(name.TrimStart(',')));
        world.Dpvs.SurfaceBounds = bounds;

        var bindings = new Dictionary<AssetKey, MaterialTechniqueSetAsset>();
        var replacements = new List<string>();
        var references = new HashSet<AssetKey>(images);
        foreach (var (key, candidates) in choices)
        {
            var native = Iw4PcMaterialRules.SelectTechnique(key.NormalizedName, materials[key],
                candidates.Where(nativeSets.ContainsKey).Select(candidate => nativeSets[candidate]).ToArray());
            AssetKey target = AssetKey.FromDefinition(native);
            references.Add(target);
            bindings.Add(key, new MaterialTechniqueSetAsset { Name = target.NormalizedName,
                WorldVertexFormat = native.WorldVertexFormat });
            if (target != key) replacements.Add($"{key.NormalizedName} -> {target.NormalizedName}");
        }
        for (int i = 0; i < assets.Count; i++)
        {
            if (assets[i] is not MaterialAsset { TechniqueSet: { } set } material || IsExternal(material)) continue;
            var target = bindings[AssetKey.FromDefinition(set)];
            assets[i] = Iw4PcMaterialRules.BindTechnique(material, target,
                nativeSets[AssetKey.FromDefinition(target)]);
        }
        if (replacements.Count != 0)
            warnings.Add($"warning: {replacements.Count} PS3 technique substitutions - " +
                string.Join(", ", replacements.Order(StringComparer.Ordinal)));

        references.ExceptWith(provided);
        foreach (var key in references)
            assets.Add(key.Family.Type == XAssetType.Image
                ? new GfxImageAsset { Name = "," + key.NormalizedName }
                : new MaterialTechniqueSetAsset { Name = "," + key.NormalizedName });
        references.ExceptWith(resident);
        foreach (var group in references.GroupBy(k => k.Family.Type))
            warnings.Add($"warning: {group.Count()} unverified PS3 {group.Key} references - " +
                string.Join(", ", group.Select(k => k.NormalizedName).Order(StringComparer.Ordinal)));
        return pool;

        // Secondary and chained aliases are plain strings, so the linker cannot
        // reach them through the loaded sound and falloff curve pointers.
        void CollectSounds(FastFileWorkspace donor, HashSet<AssetKey> selected)
        {
            var pending = new Queue<string>(missingSounds);
            while (pending.TryDequeue(out var name))
            {
                token.ThrowIfCancellationRequested();
                if (!donor.LoadedZone.Context.AssetPool.TryResolve(XAssetType.Sound, name,
                        out SoundAliasListAsset? sound) || sound is not { Count: > 0 }) continue;
                var key = AssetKey.FromDefinition(sound);
                missingSounds.Remove(name);
                knownSounds.Add(name);
                nativeRoots.Add(key);
                selected.Add(key);
                assets.Add(sound);
                foreach (var alias in sound.Aliases)
                {
                    Require(alias.SecondaryAliasName);
                    Require(alias.ChainAliasName);
                }
            }

            void Require(string? name)
            {
                if (!string.IsNullOrEmpty(name) && !knownSounds.Contains(name) && missingSounds.Add(name))
                    pending.Enqueue(name);
            }
        }

        void Collect(BaseAsset asset, HashSet<AssetKey> destination)
        {
            if (asset is not (GfxImageAsset or MaterialTechniqueSetAsset) || IsExternal(asset)) return;
            var key = AssetKey.FromDefinition(asset);
            if (!wanted.Remove(key)) return;
            if (asset is MaterialTechniqueSetAsset set) nativeSets.Add(key, set);
            if (asset is GfxImageAsset image && image.StreamData.Any(part => part.HasStreamingData))
                streamedImages.Add(key.NormalizedName, image);
            destination.Add(key);
        }
    }
}
