using System.Numerics;
using IW4.Render.EditorPreview;
using IW4.Render.Geometry;
using IW4.Render.Scheduling;
using IW4.Render.Transforms;
using Group = IW4.Render.EditorPreview.MapRenderEditorDrawGroup<IW4.Render.WebGpu.Maps.MapCameraSurface>;

namespace IW4.Render.WebGpu.Maps;

internal sealed class MapCameraQueue
{
    private readonly Dictionary<(MapRenderPickKind Kind, int Object, int Surface, int Lod, int Entity),
        MapCameraSurface> _surfaces = [];
    private readonly Dictionary<(MapRenderPickKind Kind, int Object, int Surface, int Lod, int Entity),
        List<MapCameraPass>> _candidates = [];
    private readonly MapRenderDynamicEntities? _dynamic;

    internal MapCameraQueue(MapRenderScene scene, IReadOnlyList<MapRenderInstancedTexturedBatch> models)
    {
        _dynamic = scene.DynamicEntities;
        if (_dynamic is not null)
            AddModels(_dynamic.Models, dynamicModel: true);

        AddWorld(scene.TexturedBatches);
        AddModels(models);
        Publish(-1);
        if (scene.ReceiverVariants is not { } receivers)
            return;

        foreach (var (key, batches) in receivers.World)
        {
            AddWorld(batches);
            Publish(MapCameraSurface.Route(key.Page == MapRenderWorldSurfacePageMembership.PageOne,
                key.Allocation == MapRenderTechniqueVariantAllocation.ShadowMapAllocated));
        }
        foreach (var (key, batches) in receivers.StaticModels)
        {
            AddModels(batches);
            Publish(MapCameraSurface.Route(key.Page == MapRenderStaticModelReceiverPage.StaticModelRigidNoSunShadowPage3,
                key.Allocation == MapRenderTechniqueVariantAllocation.ShadowMapAllocated));
        }
    }

    private void AddWorld(IReadOnlyList<MapRenderTexturedBatch> batches)
    {
        foreach (var batch in batches)
        {
            for (int index = 0; index < batch.PickRanges.Count; index++)
            {
                var range = batch.PickRanges[index];
                if (range.IndexCount == 0)
                    continue;
                if (range.Kind == MapRenderPickKind.GfxBrushModelSurface && _dynamic is not null &&
                    _dynamic.Brushes.TryGetValue(range.ObjectIndex, out var owners))
                {
                    foreach (int owner in owners)
                        Add(range.Kind, range.ObjectIndex, range.SurfaceIndex, -1,
                            new MapCameraPass(batch, null, index, owner));
                }
                else if (range.Kind is MapRenderPickKind.GfxSurface or MapRenderPickKind.GfxBrushModelSurface)
                    Add(range.Kind, range.ObjectIndex, range.SurfaceIndex, -1, new MapCameraPass(batch, null, index));
            }
        }
    }

    private void AddModels(IReadOnlyList<MapRenderInstancedTexturedBatch> batches, bool dynamicModel = false)
    {
        foreach (var batch in batches)
        {
            if (batch.Indices.Length == 0)
                continue;
            for (int index = 0; index < batch.Instances.Count; index++)
            {
                var instance = batch.Instances[index];
                Add(MapRenderPickKind.StaticModel, instance.ObjectIndex, instance.SurfaceIndex, batch.LodIndex,
                    new MapCameraPass(null, batch, index, dynamicModel ? instance.ObjectIndex : -1));
            }
        }
    }

    private void Add(MapRenderPickKind kind, int id, int surface, int lod, MapCameraPass pass)
    {
        var key = (kind, id, surface, lod, pass.DynamicEntity);
        if (!_candidates.TryGetValue(key, out var candidates))
            _candidates.Add(key, candidates = []);
        candidates.Add(pass);
    }

    private void Publish(int route)
    {
        foreach (var (key, candidates) in _candidates)
        {
            MapCameraPass[] chain = MapPassChain.Select(candidates, static pass => pass.Identity,
                static passes => passes.All(pass => pass.World?.ShaderExecution.RendererProgramReady ??
                    pass.ModelBatch.ShaderExecution.RendererProgramReady));
            if (chain.Length == 0)
            {
                int generic = candidates.FindIndex(pass => pass.Identity.TechniquePass.PassIndex < 0 ||
                    pass.Model is { IsGenericPreviewOnly: true });
                if (generic < 0)
                    throw new NotSupportedException($"Cannot prepare the camera passes for '{candidates[0].Identity.MaterialName}' on {key}.");
                chain = [candidates[generic]];
            }
            if (!_surfaces.TryGetValue(key, out var surface))
                _surfaces.Add(key, surface = new MapCameraSurface());
            surface.Set(chain, route);
        }
        _candidates.Clear();
    }

    internal Group[] Build(MapCameraGeometry geometry, CancellationToken cancellationToken)
    {
        var groups = new Group[_surfaces.Count];
        int ordinal = 0;
        foreach (var surface in _surfaces.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            surface.Prepare(geometry);
            var chain = surface.Representative;
            var classification = MapRenderEditorDrawBucketClassifier.Classify(
                Array.ConvertAll(chain, static pass => pass.State));
            var first = chain[0];
            Vector3 center = Vector3.Zero;
            long sortKey;
            if (classification.Bucket == MapRenderEditorDrawBucket.Translucent)
            {
                // Coplanar layers can have different triangulations. Oilrig's foam
                // writes depth at DecalBottom3 after both lower water layers.
                sortKey = (byte)first.Identity.SortKey;
                center = first.DynamicEntity >= 0 && _dynamic is not null
                    ? RenderCoordinateConverter.GameToRenderPosition(_dynamic.Entities[first.DynamicEntity].GameBounds.Center)
                    : first.Center();
            }
            else
            {
                long stage = first.World?.LightmapTexture is not null ||
                    first.Model is not null && first.Instance.CameraRegion == IW4.Game.Assets.Material.GfxCameraRegionType.LightMapOpaque
                    ? 1 : 0;
                sortKey = stage << 8 | first.Light;
            }
            groups[ordinal] = Group.FromCenter(ordinal, classification, [surface], center, sortKey);
            ordinal++;
        }
        return groups;
    }
}
