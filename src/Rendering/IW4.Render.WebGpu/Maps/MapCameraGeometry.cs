using System.Buffers;
using IW4.Render.Execution;
using IW4.Render.Materials;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

// Scene preparation shares uploads across variants with the same geometry.
internal sealed unsafe class MapCameraGeometry(GpuDevice gpu, GpuResources resources, Buffer* frame,
    MapMaterials materials, MapRsxMaterials rsx, MapShadowAtlas shadows)
{
    private readonly MapPipelines _pipelines = new(gpu, resources);
    private readonly Dictionary<nint, nint> _frameBindings = [];
    private readonly Dictionary<(float[] Inputs, int Mask), nint> _packed = [];
    private readonly Dictionary<RenderState, Dictionary<object, MapCameraMesh>> _meshes = [];
    private readonly Dictionary<(ShaderExecutionContract Execution, RenderState State, RenderState? Depth,
        IReadOnlyList<MapRenderWorldMaterialSamplerBinding> Samplers, byte Light, bool World), MapSurfaceDraw> _draws = [];
    private readonly Dictionary<Array, nint> _geometry = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(float[] Inputs, int Count, bool World, bool ModelColor), nint> _basis = [];

    internal MapCameraMesh Sky(MapRenderSky sky)
    {
        var pipeline = _pipelines.Sky();
        return new MapCameraMesh(new MapSurfaceDraw(pipeline, materials.Sky(pipeline, sky.Texture)),
            FrameBindings(pipeline), Upload(sky.Vertices, BufferUsage.Vertex), Upload(sky.Indices, BufferUsage.Index));
    }

    internal MapCameraMesh Collision(MapRenderScene scene)
    {
        var pipeline = _pipelines.Collision();
        return new MapCameraMesh(new MapSurfaceDraw(pipeline, null), FrameBindings(pipeline),
            Upload(scene.WireVertices, BufferUsage.Vertex), Upload(scene.WireIndices, BufferUsage.Index));
    }

    internal void Prepare(Span<MapCameraPass> chain)
    {
        var state = RenderState.Default;
        foreach (ref var pass in chain)
        {
            state = MapPipelines.ResolveState(pass.State, state);
            pass = pass with { Mesh = Resolve(pass, state) };
        }
    }

    private MapCameraMesh Resolve(in MapCameraPass pass, RenderState state)
    {
        object key = (object?)pass.World ?? pass.ModelBatch;
        if (!_meshes.TryGetValue(state, out var meshes))
            _meshes.Add(state, meshes = new Dictionary<object, MapCameraMesh>(ReferenceEqualityComparer.Instance));
        if (meshes.TryGetValue(key, out var cached))
            return cached;

        var world = pass.World;
        var vertices = world?.Vertices ?? pass.ModelBatch.Vertices;
        var inputs = world?.RsxVertexInputs ?? pass.ModelBatch.RsxVertexInputs;
        var indices = Upload(world?.Indices ?? pass.ModelBatch.Indices, BufferUsage.Index);
        var execution = world?.ShaderExecution ?? pass.ModelBatch.ShaderExecution;
        var samplers = world?.MaterialSamplers ?? pass.ModelBatch.MaterialSamplers;
        bool generic = pass.Model is { IsGenericPreviewOnly: true } || pass.Identity.TechniquePass.PassIndex < 0;
        var prepass = world is null ? pass.ModelBatch.EditorDepthPrepass : world.EditorDepthPrepass;
        RenderState? depthState = MapPipelines.DepthState(prepass);
        MapSurfaceDraw draw;
        Buffer* vertex;
        Buffer* basis = null;
        if (generic)
        {
            var pipeline = _pipelines.Surface(state);
            bool receives = MapMaterials.SamplesShadow(execution);
            draw = world is not null
                ? materials.World(pipeline, world, receives)
                : materials.Model(pipeline, pass.ModelBatch, receives);
            vertex = Upload(vertices, BufferUsage.Vertex);
            basis = Basis(inputs, vertices, world is not null, pass.Model?.ColorLayers.Count == 1);
        }
        else
        {
            if (!MapRsxVertices.HasInputs(inputs, vertices))
                throw new InvalidDataException($"Missing vertex inputs for '{pass.Identity.MaterialName}'.");
            // Geometry can differ while every shader input and binding stays the same.
            var drawKey = (execution, state, depthState, samplers, pass.Light, world is not null);
            if (!_draws.TryGetValue(drawKey, out var prepared))
            {
                prepared = rsx.Prepare(execution, state, samplers, pass.Light, world is not null, depthState: depthState)
                    ?? throw new NotSupportedException($"Cannot prepare '{pass.Identity.MaterialName}' pass " +
                        $"{pass.Identity.TechniquePass.PassIndex} ({execution.PixelProgram.Name}).");
                _draws.Add(drawKey, prepared);
            }
            draw = prepared;
            vertex = Inputs(inputs, draw.Inputs ?? throw new InvalidDataException("Missing RSX input layout."));
        }

        MapCameraMesh? depth = null;
        if (depthState.HasValue)
        {
            var program = draw.Depth ?? new MapSurfaceDraw(_pipelines.Depth(depthState.Value), null);
            depth = new MapCameraMesh(program, FrameBindings(program.Pipeline), vertex, indices);
        }
        var mesh = new MapCameraMesh(draw, FrameBindings(draw.Pipeline, generic), vertex, indices, basis, depth,
            world is null ? MapMaterials.Lighting(execution) : default);
        meshes.Add(key, mesh);
        return mesh;
    }

    private BindGroup* FrameBindings(RenderPipeline* pipeline, bool generic = false)
    {
        if (!_frameBindings.TryGetValue((nint)pipeline, out nint bindings))
        {
            Span<BindGroupEntry> entries = stackalloc BindGroupEntry[3];
            entries[0] = new BindGroupEntry { Buffer = frame, Size = (ulong)sizeof(MapFrame) };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = shadows.View };
            entries[2] = new BindGroupEntry { Binding = 2, Sampler = shadows.Sampler };
            bindings = (nint)resources.Bind(pipeline, 0, generic ? entries : entries[..1]);
            _frameBindings.Add((nint)pipeline, bindings);
        }
        return (BindGroup*)bindings;
    }

    private Buffer* Inputs(float[] inputs, int[] attributes)
    {
        int mask = 0;
        foreach (int register in attributes)
            mask |= 1 << register;
        if (!_packed.TryGetValue((inputs, mask), out nint buffer))
        {
            buffer = (nint)MapRsxVertices.Upload(resources, inputs, attributes, out _);
            _packed.Add((inputs, mask), buffer);
        }
        return (Buffer*)buffer;
    }

    private Buffer* Upload<T>(T[] values, BufferUsage usage) where T : unmanaged
    {
        if (_geometry.TryGetValue(values, out nint existing))
            return (Buffer*)existing;
        fixed (T* source = values)
        {
            Buffer* buffer = resources.Buffer((ulong)values.Length * (uint)sizeof(T), usage, source);
            _geometry.Add(values, (nint)buffer);
            return buffer;
        }
    }

    private Buffer* Basis(float[] inputs, float[] vertices, bool world, bool modelColor)
    {
        int count = vertices.Length / MapRenderScene.TexturedVertexFloatCount;
        ulong size = (ulong)count * (ulong)sizeof(MapSurfaceBasis);
        var key = (inputs, count, world, modelColor);
        if (!_basis.TryGetValue(key, out nint buffer))
        {
            MapSurfaceBasis[] basis = ArrayPool<MapSurfaceBasis>.Shared.Rent(count);
            try
            {
                MapSurfaceBasis.Pack(inputs, basis.AsSpan(0, count), world, modelColor);
                fixed (MapSurfaceBasis* source = basis)
                    buffer = (nint)resources.Buffer(size, BufferUsage.Vertex, source);
                _basis.Add(key, buffer);
            }
            finally
            {
                ArrayPool<MapSurfaceBasis>.Shared.Return(basis);
            }
        }
        return (Buffer*)buffer;
    }
}
