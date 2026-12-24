using IW4.Render.Execution;
using IW4.Render.Geometry;
using IW4.Render.Scheduling.StaticModels;

namespace IW4.Render.WebGpu.Maps;

internal static class MapModelBatches
{
    // Keep a complete authored pass chain for each prepared surface/LOD.
    // Incomplete chains use one generic preview draw in ordinary regions.
    internal static IReadOnlyList<MapRenderInstancedTexturedBatch> Select(
        MapRenderScene scene, out IReadOnlyList<MapRenderInstancedTexturedBatch> emissive)
    {
        var batches = scene.StaticModelLodTexturedBatches.Count == 0
            ? scene.InstancedTexturedBatches
            : scene.StaticModelLodTexturedBatches;
        var exact = scene.ExactNormalCameraStaticModelTexturedBatches;
        var candidates = new Dictionary<(int Object, int Surface, int Lod),
            List<MapRenderInstancedTexturedBatch>>();
        var afterSun = new HashSet<MapRenderInstancedTexturedBatch>(ReferenceEqualityComparer.Instance);
        foreach (MapRenderInstancedTexturedBatch batch in exact)
        {
            if (MapRenderStaticCameraRegionPolicy.ResolveUniformRegion(batch.Instances) ==
                    MapRenderStaticCameraRegionPolicy.EmissiveCameraRegion ||
                batch.ShaderExecution.RuntimeSamplerRequirements.Any(requirement =>
                    requirement.ResourceKind is ShaderRuntimeSamplerResourceKind.ProcessedFloatZ or
                        ShaderRuntimeSamplerResourceKind.ResolvedPostSun))
                afterSun.Add(batch);

            foreach (MapRenderStaticModelInstance instance in batch.Instances)
            {
                if (!MapRenderStaticCameraRegionPolicy.OwnsNormalCameraColor(instance.CameraRegion))
                    continue;
                var key = (instance.ObjectIndex, instance.SurfaceIndex, batch.LodIndex);
                if (!candidates.TryGetValue(key, out List<MapRenderInstancedTexturedBatch>? group))
                    candidates.Add(key, group = []);
                group.Add(batch);
            }
        }

        var authored = new Dictionary<(int Object, int Surface, int Lod), MapRenderInstancedTexturedBatch[]>();
        Func<IReadOnlyList<MapRenderInstancedTexturedBatch>, bool> ready = Ready;
        foreach (var (key, group) in candidates)
        {
            var ordered = MapPassChain.Select(group, static batch => batch.Pass, ready);
            if (ordered.Length != 0)
                authored.Add(key, ordered);
        }

        bool Ready(IReadOnlyList<MapRenderInstancedTexturedBatch> chain) =>
            chain.All(batch => !batch.IsGenericPreviewOnly && batch.ShaderExecution.RendererProgramReady) &&
            (!chain.Any(afterSun.Contains) || chain.All(MapEmissiveDraw.Supports));

        var selected = new List<MapRenderInstancedTexturedBatch>();
        var effects = new List<MapRenderInstancedTexturedBatch>();
        foreach (MapRenderInstancedTexturedBatch batch in exact)
        {
            int pass = batch.Pass.TechniquePass.PassIndex;
            var instances = batch.Instances.Where(instance =>
                authored.TryGetValue((instance.ObjectIndex, instance.SurfaceIndex, batch.LodIndex), out var chain) &&
                (uint)pass < (uint)chain.Length && ReferenceEquals(chain[pass], batch)).ToArray();
            if (instances.Length == 0)
                continue;
            var first = instances[0];
            var passes = authored[(first.ObjectIndex, first.SurfaceIndex, batch.LodIndex)];
            var target = passes.Any(afterSun.Contains) ? effects : selected;
            target.Add(instances.Length == batch.Instances.Count ? batch : batch with { Instances = instances });
        }

        var fallback = new HashSet<(int Object, int Surface, int Lod)>();
        foreach (MapRenderInstancedTexturedBatch batch in batches)
        {
            var instances = batch.Instances.Where(instance =>
            {
                var key = (instance.ObjectIndex, instance.SurfaceIndex, batch.LodIndex);
                return MapRenderStaticCameraRegionPolicy.AllowsGenericNormalCameraFallback(instance.CameraRegion) &&
                    !authored.ContainsKey(key) && fallback.Add(key);
            }).ToArray();
            if (instances.Length != 0)
                selected.Add(batch with { Instances = instances });
        }
        emissive = effects;
        return selected;
    }
}
