using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Maps;

// Exclusive to one device and one preview at a time. The archive only predicts
// what to compile. A live draw must match both complete WGSL sources, its
// vertex layout and its render state before it can reuse a native pipeline.
internal sealed unsafe class MapPipelineCache
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _shaderResources;
    private readonly string _header = GpuResources.ShaderSource("Graphics.RsxTexture", "Maps.Frame", "Maps.Rsx");
    private readonly Dictionary<string, nint> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<MapPipelineSource, (nint Handle, GpuResources Lifetime)> _pipelines = [];
    private readonly HashSet<MapPipelineSource> _used = [];
    private MapRsxPipelines? _programs;

    internal MapPipelineCache(GpuDevice gpu, GpuResources resources)
    {
        _gpu = gpu;
        _shaderResources = new GpuResources(gpu);
        resources.Own(_shaderResources.Dispose);
        resources.Own(ReleasePipelines);
    }

    internal int Count => _pipelines.Count;

    // Warmup finishes before material binding. Reuse its lowered programs for
    // that build only, still matching every draw against the full source.
    internal MapRsxPipelines Programs => _programs ??= new();

    internal void Prime(MapPipelineSource source) => Pipeline(source);

    internal RenderPipeline* Get(MapPipelineSource source)
    {
        _used.Add(source);
        return Pipeline(source);
    }

    internal MapPipelineArchive Complete()
    {
        _programs = null;
        _shaderResources.Dispose();
        _modules.Clear();
        // Pass selection may have rejected a predicted shader. Keep only the
        // pipelines chosen for this map, both on the idle device and on disk.
        foreach (var (source, pipeline) in _pipelines)
        {
            if (_used.Contains(source)) continue;
            _pipelines.Remove(source);
            pipeline.Lifetime.Dispose();
        }
        var archive = MapPipelineArchive.Capture(_used);
        _used.Clear();
        return archive;
    }

    private void ReleasePipelines()
    {
        foreach (var pipeline in _pipelines.Values)
            pipeline.Lifetime.Dispose();
        _pipelines.Clear();
    }

    private ShaderModule* Module(string source)
    {
        if (!_modules.TryGetValue(source, out nint module))
        {
            module = (nint)_shaderResources.CompileShader(_header + source);
            _modules.Add(source, module);
        }
        return (ShaderModule*)module;
    }

    private RenderPipeline* Pipeline(MapPipelineSource recipe)
    {
        if (_pipelines.TryGetValue(recipe, out var cached))
            return (RenderPipeline*)cached.Handle;

        var lifetime = new GpuResources(_gpu);
        try
        {
            RenderPipeline* pipeline = Create(recipe, lifetime);
            _pipelines.Add(recipe, ((nint)pipeline, lifetime));
            return pipeline;
        }
        catch
        {
            lifetime.Dispose();
            throw;
        }
    }

    internal void PrimeDriver(MapPipelineSource source)
    {
        using var temporary = new GpuResources(_gpu);
        Create(source, temporary);
    }

    private RenderPipeline* Create(MapPipelineSource recipe, GpuResources lifetime)
    {
        VertexAttribute* attributes = stackalloc VertexAttribute[recipe.InputCount];
        for (uint i = 0; i < recipe.InputCount; i++)
            attributes[i] = GpuPipeline.Attribute(i, VertexFormat.Float32x4, i * 4);
        var layout = new VertexBufferLayout
        {
            ArrayStride = (ulong)recipe.InputCount * 4 * sizeof(float),
            AttributeCount = (nuint)recipe.InputCount,
            Attributes = attributes
        };
        uint rowCount = (uint)Math.Max(1, recipe.CloudFrames) * 4;
        VertexAttribute* rows = stackalloc VertexAttribute[(int)rowCount];
        return GpuPipeline.Create(_gpu, lifetime, Module(recipe.Vertex), "rsxVertex"u8,
            recipe.Fragment is null ? "rsxDepth"u8 : "rsxFragment"u8,
            [layout, MapPipelines.Placements(rows, rowCount, 16)], TextureFormat.Rgba8Unorm, recipe.State,
            fragmentShader: recipe.Fragment is null ? null : Module(recipe.Fragment));
    }
}
