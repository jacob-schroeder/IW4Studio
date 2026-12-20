using IW4.Game.Assets;
using IW4.Game.Assets.Fx;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Studio.Documents;
using static MapConverter.Game.IW4.PS3.Conversion.Ps3MapPackage;

namespace MapConverter.Game.IW4.PC.Conversion;

internal static class Iw4PcStockAssets
{
    internal static LinkAssetPool Bind(LinkAssetPool pool, List<BaseAsset> assets, List<AssetKey> roots,
        string source, (XAssetType Type, string Target, string Name)[] bindings, CancellationToken token)
    {
        using var workspace = new FastFileDocumentService().Open(new FastFileDocumentOpenRequest(source, Isolated.Instance));
        var map = assets.Where(a => !IsExternal(a)).ToDictionary(AssetKey.FromDefinition);
        var stock = workspace.LoadedZone.Context.AssetPool.Slots.Select(slot => slot.CanonicalAsset)
            .Where(a => a is (XModelAsset or XModelSurfsAsset or FxEffectDefAsset or MaterialAsset) && !IsExternal(a))
            // Retain the map's existing icon material when aliasing it for another team.
            .Where(a => a is not MaterialAsset || !map.ContainsKey(AssetKey.FromDefinition(a)))
            .ToDictionary(AssetKey.FromDefinition);
        var sources = new List<LinkAssetProviderSource>();
        foreach (var (type, target, name) in bindings)
        {
            token.ThrowIfCancellationRequested();
            var family = CanonicalAssetFamily.FromSerializedType(type);
            var key = AssetKey.FromWireName(family, target);
            if (map.ContainsKey(key)) continue;
            var original = AssetKey.FromWireName(family, name);
            if (!stock.TryGetValue(original, out var asset) && !map.TryGetValue(original, out asset))
                throw new InvalidDataException($"Missing stock asset {original} for {key} in '{source}'.");
            sources.Add(new LinkAssetProviderSource(asset, serializedName: target).AsAuthoredDetached());
            roots.Add(key);
        }

        // Only the requested roots can be renamed. Keep the original
        // surface, material and streamed-image keys for their dependencies.
        var imports = new LinkAssetPool(sources);
        var native = workspace.InitialLinkRequest.Assets;
        // A stock model can refer to a common_mp material through a separate
        // comma-prefixed provider. Preserve those external claims too.
        var available = native.Providers.OrderBy(p => p.IsReferencePlaceholder).ToLookup(p => p.Key);
        var existing = pool.Providers.Where(p => !p.IsReferencePlaceholder).Select(p => p.Key).ToHashSet();
        var selected = new HashSet<AssetKey>();
        var pending = new Queue<LinkAssetProvider>(imports.Providers);
        while (pending.TryDequeue(out var provider))
        {
            foreach (var (type, name, _, external) in provider.CaptureNativeDependencies(token))
            {
                var key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name);
                if (external || existing.Contains(key) || selected.Contains(key)) continue;
                if (map.TryGetValue(key, out var owned) && owned is not XModelSurfsAsset) continue;
                if (available[key].FirstOrDefault() is not { } dependency)
                {
                    if (owned is not null) continue;
                    throw new InvalidDataException($"Missing stock dependency {key} for {provider.Key} in '{source}'.");
                }
                selected.Add(key);
                pending.Enqueue(dependency);
            }
        }
        // Stock LODs can point into index buffers owned by unrelated models.
        // Let the map linker write each selected mesh from its decoded arrays,
        // keeping the original import identities for images and their PAKs.
        foreach (var key in selected.Where(k => k.Family.Type == XAssetType.XModelSurfs).ToArray())
        {
            if (available[key].First().IsReferencePlaceholder) continue;
            if (stock.GetValueOrDefault(key) is not XModelSurfsAsset mesh)
                throw new InvalidDataException($"Missing stock mesh {key}.");
            if (map.GetValueOrDefault(key) is XModelSurfsAsset pc)
            {
                if (mesh.NumSurfs != pc.NumSurfs)
                    throw new InvalidDataException($"Incompatible stock mesh {key}.");
                assets.Remove(pc);
            }
            assets.Add(mesh);
            selected.Remove(key);
        }
        return pool.WithHighestPrecedencePool(native.ForKeys(selected)).WithHighestPrecedencePool(imports);
    }
}
