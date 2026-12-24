using System.Numerics;
using System.Runtime.CompilerServices;
using IW4.Game.Assets.XModel;
using IW4.Render.Geometry;
using IW4.Render.Geometry.Shadows;
using IW4.Render.Scheduling.Shadows;
using IW4.Render.Scheduling.StaticModels;
using IW4.Render.Techniques;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapShadowCasters
{
    private const int Stride = MapRenderStaticInstanceBufferPacker.PlacementOnlyFloatStride;
    private readonly GpuDevice _gpu;
    private readonly Buffer*[] _projections;
    private readonly Buffer* _placements;
    private readonly float[] _rows;
    private readonly List<(MapShadowMesh Mesh, IReadOnlyList<MapRenderSunShadowWorldCasterSurfaceSpan> Spans)> _world = [];
    private readonly List<(MapShadowMesh Mesh, int Lod, IReadOnlyList<MapRenderSunShadowStaticCasterInstance> Instances)> _models = [];
    private readonly Dictionary<int, (XModelAsset Model, MapRenderSunShadowStaticCasterInstance Instance)> _objects = [];
    private readonly MapDynamicDraws? _dynamicDraws;
    private readonly List<(MapShadowMesh Mesh, MapRenderDynamicShadowBatch Batch)> _dynamicMeshes = [];
    private readonly HashSet<int> _unsupportedSurfaces;
    private readonly HashSet<(int Object, int Lod)> _incompleteModels;
    private readonly HashSet<int> _missingModels;
    private readonly HashSet<int> _surfaces = [];
    private readonly int[] _lods;
    private readonly MapRenderSunShadowWorldCasterDrawRun[] _runs;
    private WebGPU Api => _gpu.Api;

    internal MapShadowCasters(GpuDevice gpu, GpuResources resources, GpuTextures textures,
        MapRenderScene scene, bool hasSpots, MapDynamicDraws? dynamicDraws)
    {
        _gpu = gpu;
        int tiles = MapShadowAtlas.SunTiles + (hasSpots ? MapRenderSpotShadowAtlasLayout.MaximumEntryCount : 0);
        _projections = new Buffer*[tiles];
        for (int i = 0; i < tiles; i++)
            _projections[i] = resources.Buffer((ulong)sizeof(MapShadowProjection), BufferUsage.Uniform);

        ShaderModule* shader = resources.Shader("Graphics.RsxTexture", "Maps.Placement", "Maps.Shadow");
        var pipelines = new Dictionary<(RenderState, bool), MapShadowPipeline>();
        _unsupportedSurfaces = scene.SunShadowWorldCasterRejections
            .Where(rejection => !rejection.IsNativeSelectorRejection)
            .Select(rejection => rejection.SurfaceIndex).ToHashSet();
        int maxRuns = 0;
        foreach (var batch in MapRenderSunShadowWorldCasterPacker.Pack(scene.SunShadowWorldCasterBatches))
        {
            _world.Add((Upload(batch.Material, batch.Geometry, batch.CutoutTexture), batch.Spans));
            maxRuns = Math.Max(maxRuns, batch.Spans.Count);
        }
        _runs = new MapRenderSunShadowWorldCasterDrawRun[maxRuns];

        var loaded = new HashSet<(int Object, int Lod, int Surface)>();
        int capacity = 1;
        foreach (var batch in scene.SunShadowStaticCasterBatches)
        {
            _models.Add((Upload(batch.Material, batch.Geometry, batch.CutoutTexture), batch.LodIndex, batch.Instances));
            capacity = checked(capacity + batch.Instances.Count);
            foreach (var instance in batch.Instances)
            {
                _objects.TryAdd(instance.ObjectIndex, (batch.Model, instance));
                loaded.Add((instance.ObjectIndex, batch.LodIndex, batch.MaterialSurfaceIndex));
            }
        }
        // Every tile visits every caster candidate. Index the selection by the
        // scene's static object ID instead of hashing each material surface.
        _lods = _objects.Count == 0 ? [] : new int[checked(_objects.Keys.Max() + 1)];
        _dynamicDraws = dynamicDraws;
        if (dynamicDraws is not null)
        {
            foreach (var batch in dynamicDraws.Scene.Casters)
            {
                _dynamicMeshes.Add((Upload(batch.Material, batch.Geometry, batch.CutoutTexture), batch));
                capacity = checked(capacity + batch.EntityIndices.Length);
            }
        }
        _incompleteModels = scene.SunShadowStaticCasterExpectations
            .Where(row => !loaded.Contains((row.ObjectIndex, row.LodIndex, row.MaterialSurfaceIndex)))
            .Select(row => (row.ObjectIndex, row.LodIndex)).ToHashSet();

        _missingModels = _incompleteModels.Select(key => key.Object).Where(index => !_objects.ContainsKey(index)).ToHashSet();

        // The first placement is the identity for all world geometry. Each
        // tile needs a distinct range until the command buffer is submitted.
        _rows = new float[checked(capacity * Stride)];
        _rows[0] = _rows[5] = _rows[10] = 1;
        _placements = resources.Buffer((ulong)tiles * (ulong)_rows.Length * sizeof(float), BufferUsage.Vertex);

        MapShadowMesh Upload(MapRenderSunShadowCasterMaterialPlan material,
            MapRenderSunShadowCasterGeometry geometry, Texture? mask)
        {
            var key = (material.State, geometry.HasCutoutUv);
            if (!pipelines.TryGetValue(key, out var pipeline))
            {
                pipeline = new MapShadowPipeline(gpu, resources, shader, _projections,
                    material.State, geometry.HasCutoutUv);
                pipelines.Add(key, pipeline);
            }
            return new MapShadowMesh(resources, textures, geometry, mask, pipeline);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal bool Draw(RenderPassEncoder* pass, int tile, Matrix4x4 projection, Vector3 eye,
        IReadOnlyList<int> surfaces, IReadOnlyList<MapRenderSunShadowStaticCasterIdentity> instances,
        int spotLight = 0)
    {
        _surfaces.Clear();
        _surfaces.UnionWith(surfaces);
        if (_surfaces.Overlaps(_unsupportedSurfaces) || !SelectModels(instances, eye))
            return false;

        // TU1.14 registers sm_{sun,spot}PolygonOffset{Scale,Bias} at 0x353B98.
        var view = new MapShadowProjection(RenderCoordinateConverter.RenderToGameMatrix * projection,
            tile < MapShadowAtlas.SunTiles ? new Vector4(2, 25, 0, 0) : new Vector4(5, 700, 0, 0));
        Api.QueueWriteBuffer(_gpu.Queue, _projections[tile], 0, &view, (nuint)sizeof(MapShadowProjection));
        ulong capacity = (ulong)_rows.Length * sizeof(float);
        ulong offset = (ulong)tile * capacity;
        Api.RenderPassEncoderSetVertexBuffer(pass, 1, _placements, offset, capacity);
        MapShadowPipeline? active = null;
        foreach (var (mesh, spans) in _world)
        {
            int count = MapRenderSunShadowWorldCasterPacker.CompactAdmittedDrawRuns(spans, _surfaces, _runs);
            if (count == 0)
                continue;
            mesh.Bind(Api, pass, tile, ref active);
            foreach (var run in _runs.AsSpan(0, count))
                Api.RenderPassEncoderDrawIndexed(pass, run.IndexCount, 1, run.FirstIndex, 0, 0);
        }

        int next = 1;
        foreach (var (mesh, lod, candidates) in _models)
        {
            int first = next;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (_lods[candidate.ObjectIndex] != lod)
                    continue;

                MapRenderStaticInstanceBufferPacker.WritePlacement(candidate.Instance, _rows.AsSpan(next * Stride));
                next++;
            }
            DrawInstances(pass, tile, mesh, first, next, ref active);
        }

        if (_dynamicDraws is not null)
            next = DrawDynamic(pass, tile, spotLight, _dynamicDraws, next, ref active);

        fixed (float* values = _rows)
            Api.QueueWriteBuffer(_gpu.Queue, _placements, offset, values, (nuint)(next * Stride * sizeof(float)));
        return true;
    }

    private int DrawDynamic(RenderPassEncoder* pass, int tile, int spotLight,
        MapDynamicDraws draws, int next, ref MapShadowPipeline? active)
    {
        foreach (var (mesh, batch) in _dynamicMeshes)
        {
            int first = next;
            foreach (int id in batch.EntityIndices)
            {
                if (!draws.Casts(id, batch.LodIndex, tile, spotLight))
                    continue;
                MapRenderStaticInstanceBufferPacker.WritePlacement(
                    draws.Scene.Entities[id].Placement, _rows.AsSpan(next * Stride));
                next++;
            }
            DrawInstances(pass, tile, mesh, first, next, ref active);
        }
        return next;
    }

    private void DrawInstances(RenderPassEncoder* pass, int tile, MapShadowMesh mesh,
        int first, int end, ref MapShadowPipeline? active)
    {
        if (first == end)
            return;

        mesh.Bind(Api, pass, tile, ref active);
        Api.RenderPassEncoderDrawIndexed(pass, mesh.IndexCount, (uint)(end - first), 0, 0, (uint)first);
    }

    private bool SelectModels(IReadOnlyList<MapRenderSunShadowStaticCasterIdentity> instances, Vector3 eye)
    {
        Array.Fill(_lods, MapRenderStaticModelLodSelector.CulledLodIndex);
        foreach (var identity in instances)
        {
            int index = identity.ObjectIndex;
            if (!_objects.TryGetValue(index, out var owner))
            {
                if (_missingModels.Contains(index))
                    return false;
                continue;
            }

            var instance = owner.Instance;
            if (!MapRenderSunShadowStaticCasterObjectSelection.TrySelectLod(owner.Model, eye,
                    instance.GameOrigin, instance.PlacementScale, instance.CullDistance, out int lod))
                continue;
            if (_incompleteModels.Contains((index, lod)))
                return false;
            _lods[index] = lod;
        }
        return true;
    }
}
