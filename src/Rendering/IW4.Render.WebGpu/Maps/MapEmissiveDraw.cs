using IW4.Render.Geometry;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Shaders;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

// The normal camera submits emissive materials after the sun sprite.
// ProcessedFloatZ is available here because scene depth is read-only.
internal sealed unsafe class MapEmissiveDraw
{
    private const int PlacementStride = MapRenderStaticInstanceBufferPacker.LightingAwareFloatStride;
    private readonly RenderPipeline* _pipeline;
    private readonly BindGroup* _material;
    private readonly Buffer* _vertices;
    private readonly Buffer* _indices;
    private readonly Buffer* _placements;
    private readonly ulong _vertexBytes;
    private readonly uint _indexCount;
    private readonly int _lod;
    private readonly int[] _objects;
    private readonly bool _usesProcessedDepth;
    private readonly bool _usesPostSun;
    private BindGroup* _frame;

    internal bool Animated { get; }

    internal static bool Supports(MapRenderInstancedTexturedBatch batch)
    {
        return RsxFrameSamplers.TryResolve(batch.ShaderExecution, depthAvailable: true, postSunAvailable: true, out _) &&
            batch.Indices.Length != 0 && MapRsxVertices.HasInputs(batch.RsxVertexInputs, batch.Vertices) &&
            batch.State.PolygonOffsetMode != RenderPolygonOffsetMode.Inherit &&
            batch.State is { DepthWriteEnabled: false, BlendEnabled: true, StencilEnabled: false };
    }

    internal static MapEmissiveDraw[] Create(GpuResources resources, MapRsxMaterials rsx,
        IReadOnlyList<MapRenderInstancedTexturedBatch> batches)
    {
        var draws = new List<MapEmissiveDraw>(batches.Count);
        foreach (var batch in batches)
        {
            MapSurfaceDraw? program = rsx.Prepare(batch.ShaderExecution, batch.State,
                batch.MaterialSamplers, batch.SceneLightIndex, world: false,
                processedDepthAvailable: true, resolvedPostSunAvailable: true);
            if (program?.Inputs is not { Length: > 0 } inputs)
                throw new NotSupportedException($"Cannot prepare emissive pass '{batch.Pass.MaterialName}' " +
                    $"({batch.ShaderExecution.PixelProgram.Name}).");
            draws.Add(new MapEmissiveDraw(resources, program, inputs, batch));
        }
        return draws.ToArray();
    }

    private MapEmissiveDraw(GpuResources resources, MapSurfaceDraw program, int[] inputs,
        MapRenderInstancedTexturedBatch batch)
    {
        Animated = program.Animated;
        _pipeline = program.Pipeline;
        _material = program.Material;
        _lod = batch.LodIndex;
        _objects = batch.Instances.Select(instance => instance.ObjectIndex).ToArray();
        _usesProcessedDepth = program.FrameSamplers.ProcessedFloatZ.HasValue;
        _usesPostSun = program.FrameSamplers.ResolvedPostSun.HasValue;
        _vertices = MapRsxVertices.Upload(resources, batch.RsxVertexInputs, inputs, out _vertexBytes);
        _indexCount = (uint)batch.Indices.Length;
        var rows = new float[checked(_objects.Length * PlacementStride)];
        MapRenderStaticInstanceBufferPacker.PackAll(batch.Instances,
            MapMaterials.Lighting(batch.ShaderExecution), rows);
        fixed (uint* indices = batch.Indices)
        fixed (float* placements = rows)
        {
            _indices = resources.Buffer((ulong)_indexCount * sizeof(uint), BufferUsage.Index, indices);
            _placements = resources.Buffer((ulong)rows.Length * sizeof(float), BufferUsage.Vertex, placements);
        }
    }

    internal bool SamplesPostSun => _usesPostSun;

    internal void Resize(GpuResources targets, Buffer* constants, TextureView* depth,
        TextureView* postSun, Sampler* sampler)
    {
        if (constants == null || (_usesProcessedDepth && depth == null) || (_usesPostSun && postSun == null))
            throw new ArgumentException("Emissive rendering requires its frame textures and constants.");
        _frame = MapFrame.Bind(targets, _pipeline, constants,
            _usesProcessedDepth ? depth : null, _usesPostSun ? postSun : null, sampler);
    }

    internal static bool AnyVisible(MapEmissiveDraw[] draws, MapStaticDraws models, bool animatedOnly = false)
    {
        foreach (var draw in draws)
        {
            if (animatedOnly && !draw.Animated) continue;
            foreach (int id in draw._objects)
            {
                if (models.IsSelected(id, draw._lod))
                    return true;
            }
        }
        return false;
    }

    internal void Draw(WebGPU api, RenderPassEncoder* pass, MapStaticDraws models)
    {
        bool bound = false;
        for (int i = 0; i < _objects.Length; i++)
        {
            if (!models.IsSelected(_objects[i], _lod))
                continue;
            if (!bound)
            {
                api.RenderPassEncoderSetPipeline(pass, _pipeline);
                api.RenderPassEncoderSetBindGroup(pass, 0, _frame, 0, null);
                api.RenderPassEncoderSetBindGroup(pass, 1, _material, 0, null);
                api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, _vertexBytes);
                api.RenderPassEncoderSetVertexBuffer(pass, 1, _placements, 0,
                    (ulong)_objects.Length * PlacementStride * sizeof(float));
                api.RenderPassEncoderSetIndexBuffer(pass, _indices, IndexFormat.Uint32, 0,
                    (ulong)_indexCount * sizeof(uint));
                bound = true;
            }
            api.RenderPassEncoderDrawIndexed(pass, _indexCount, 1, 0, 0, (uint)i);
        }
    }
}
