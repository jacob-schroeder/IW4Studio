using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IW4.Render.EditorPreview;
using IW4.Render.Geometry;
using IW4.Render.Scheduling.Dpvs;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;
using Group = IW4.Render.EditorPreview.MapRenderEditorDrawGroup<IW4.Render.WebGpu.Maps.MapCameraSurface>;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapCameraDraws
{
    private const int Stride = MapRenderStaticInstanceBufferPacker.LightingAwareFloatStride;
    private readonly GpuDevice _gpu;
    private readonly MapStaticDraws _models;
    private readonly MapDynamicDraws? _dynamic;
    private readonly MapShadowAtlas _shadows;
    private readonly Group[] _groups;
    private readonly List<MapCameraRange> _depth = [];
    private readonly List<MapCameraRange> _color = [];
    private readonly float[] _rows;
    private readonly Buffer* _placements;
    private readonly int _fixedCount;
    private int _count;

    internal bool Animated { get; private set; }

    internal MapCameraDraws(GpuDevice gpu, GpuResources resources, Buffer* frame, MapRenderScene scene,
        IReadOnlyList<MapRenderInstancedTexturedBatch> models, MapMaterials materials, MapRsxMaterials rsx,
        MapShadowAtlas shadows, MapStaticDraws staticDraws, MapDynamicDraws? dynamicDraws,
        CancellationToken cancellationToken)
    {
        _gpu = gpu;
        _shadows = shadows;
        _models = staticDraws;
        _dynamic = dynamicDraws;
        var geometry = new MapCameraGeometry(gpu, resources, frame, materials, rsx, shadows);
        _groups = new MapCameraQueue(scene, models).Build(geometry, cancellationToken);
        foreach (var sky in scene.Skies)
        {
            if (sky.Indices.Length > 0)
                _color.Add(new MapCameraRange(geometry.Sky(sky), 0, sky.Indices.Length, 0, 1));
        }
        if (scene.TexturedBatches.Count == 0 && scene.WireIndices.Length > 0)
            _color.Add(new MapCameraRange(geometry.Collision(scene), 0, scene.WireIndices.Length, 0, 1));
        _fixedCount = _color.Count;
        if (_fixedCount == 0 && _groups.Length == 0)
            throw new InvalidDataException($"Scene '{scene.Name}' contains no drawable geometry.");

        int capacity = 1 + _groups.Sum(group => group.AuthoredPassSpan[0].PlacementCapacity);
        _rows = new float[checked(capacity * Stride)];
        _rows[4] = _rows[9] = _rows[14] = 1;
        _placements = resources.Buffer((ulong)_rows.Length * sizeof(float), BufferUsage.Vertex);
    }

    // First-use compilation keeps the JIT from recompiling long visibility,
    // shadow and FX loops on the render thread during the first camera turn.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void Update(RenderCamera camera, MapRenderWorldDpvsViewVisibility? visibility)
    {
        _color.RemoveRange(_fixedCount, _color.Count - _fixedCount);
        _depth.Clear();
        _count = 1;
        Animated = false;
        var ordered = MapRenderEditorDrawQueueSorter.SortImmutableFrame(_groups, camera.Position, camera.Forward);
        for (int i = 0; i < ordered.Count; i++)
        {
            var surface = ordered[i].AuthoredPassSpan[0];
            var chain = surface.Select(_shadows, _models, _dynamic, visibility);
            bool depthRecorded = false;
            foreach (ref readonly var source in chain)
            {
                var mesh = source.Mesh ?? throw new InvalidOperationException("Unprepared map camera pass.");
                Animated |= mesh.Animated;
                int placement = Place(source, mesh.Lighting);
                if (!depthRecorded && mesh.Depth is { } depth)
                {
                    Append(_depth, depth, source.Start, source.Count, placement);
                    depthRecorded = true;
                }
                Append(_color, mesh, source.Start, source.Count, placement);
            }
        }
        fixed (float* rows = _rows)
            _gpu.Api.QueueWriteBuffer(_gpu.Queue, _placements, 0, rows, (nuint)_count * Stride * sizeof(float));
    }

    private int Place(in MapCameraPass pass, MapRenderStaticInstanceLightingPayload lighting)
    {
        if (pass.Model is null && pass.DynamicEntity < 0)
            return 0;
        int index = _count++;
        var rows = _rows.AsSpan(index * Stride, Stride);
        if (pass.Model is not null)
        {
            MapRenderStaticInstanceBufferPacker.WriteInstance(pass.Instance, lighting,
                rows, pass.DynamicEntity < 0 ? _models.LightingCoordinates : null);
        }
        else if (_dynamic is not null)
        {
            rows[..4].Clear();
            MapRenderStaticInstanceBufferPacker.WritePlacement(_dynamic.Scene.Entities[pass.DynamicEntity].CameraPlacement, rows[4..]);
        }
        return index;
    }

    private static void Append(List<MapCameraRange> draws, MapCameraMesh mesh, int first, int count, int placement)
    {
        if (draws.Count > 0)
        {
            ref var last = ref CollectionsMarshal.AsSpan(draws)[^1];
            if (last.Mesh == mesh)
            {
                if (last.Placement == placement && last.First + last.Count == first)
                {
                    last = last with { Count = last.Count + count };
                    return;
                }
                if (last.First == first && last.Count == count && last.Placement + last.Instances == placement)
                {
                    last = last with { Instances = last.Instances + 1 };
                    return;
                }
            }
        }
        draws.Add(new MapCameraRange(mesh, first, count, placement, 1));
    }

    internal void Draw(RenderPassEncoder* pass)
    {
        _gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 1, _placements, 0, WebGPU.WholeSize);
        Submit(pass, _depth);
        Submit(pass, _color);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Submit(RenderPassEncoder* pass, List<MapCameraRange> draws)
    {
        MapCameraMesh? active = null;
        foreach (ref readonly var draw in CollectionsMarshal.AsSpan(draws))
        {
            if (active != draw.Mesh)
            {
                active = draw.Mesh;
                active.Bind(_gpu.Api, pass);
            }
            _gpu.Api.RenderPassEncoderDrawIndexed(pass, (uint)draw.Count, (uint)draw.Instances,
                (uint)draw.First, 0, (uint)draw.Placement);
        }
    }
}
