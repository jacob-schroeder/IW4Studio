using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IW4.Render.Collision;
using IW4.Render.EditorPreview;
using IW4.Render.Geometry;
using IW4.Render.Materials;
using IW4.Render.SceneBuilding;
using IW4.Render.Techniques;
using IW4.Render.Transforms;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.XModel;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapFxPlayback : IDisposable
{
    private readonly IReadOnlyList<MapFxPlacement> _placements;
    private readonly IReadOnlySet<string>? _litMaterials;
    private readonly FxSimulation _simulation;
    private readonly Buffer* _viewModelFrame;
    private readonly Dictionary<MapFxVariant, (MapFxDraw[] Passes, bool Early)> _materials = [];
    private readonly Dictionary<MapFxVariant, List<MapFxDraw[]>> _streams = [];
    private readonly Dictionary<MapFxVariant, int> _streamUse = [];
    private readonly Dictionary<string, FxDrawBatch> _scratch = new(StringComparer.Ordinal);
    private readonly List<(MapFxVariant Material, FxDrawBatch Batch, bool ViewModel)> _runs = [];
    private readonly FxTriangleFilter _filter = new();
    private readonly List<MapFxDraw> _early = [];
    private readonly List<MapFxDraw> _late = [];
    private readonly List<MapFxDraw> _viewModel = [];
    private readonly List<string> _diagnostics;
    private readonly HashSet<string> _runtimeBlockers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lightmappedMarks = new(StringComparer.Ordinal);
    private int _runCount;

    internal bool HasDraws => _materials.Count != 0 || _placements.Any(item => item.Definition.HasLights);
    internal IReadOnlyList<FxSceneLight> Lights => _simulation.Lights;
    internal bool HasViewModelDraws => _viewModel.Count != 0;
    internal bool HasLateDraws => _late.Count != 0;
    internal bool SamplesPostSun => _materials.Values.Any(group =>
        group.Passes.Any(draw => draw.SamplesPostSun));

    internal MapFxPlayback(GpuDevice gpu, GpuResources resources, MapRsxMaterials materials,
        XModelRenderScene scene, IReadOnlyList<MapFxPlacement> placements, MapCollisionWorld? collision,
        List<string> diagnostics, IReadOnlySet<string>? litMaterials = null, Buffer* viewModelFrame = null,
        IReadOnlyDictionary<byte, MapRenderWorldMaterialSamplerBinding>? markLightmaps = null)
    {
        _placements = placements;
        _litMaterials = litMaterials;
        _viewModelFrame = viewModelFrame;
        _simulation = new FxSimulation(collision)
        {
            ViewModelBatches = viewModelFrame == null ? null : new(StringComparer.Ordinal)
        };
        _diagnostics = diagnostics;
        var environment = new PreviewEnvironment(resources);
        var programs = new Dictionary<(XModelRenderAuthoredPass, MapRenderWorldMaterialSamplerBinding?, byte?), MapSurfaceDraw?>();
        try
        {
            foreach (XModelRenderSurface surface in scene.Lods[0].Surfaces)
            {
                if (!surface.AuthoredGroupReady || surface.AuthoredPasses.Count == 0)
                    continue;
                if (markLightmaps is not null && surface.AuthoredPasses.Any(pass =>
                    pass.MaterialSamplers.Contains(FxMaterialSceneBuilder.MarkLightmapSampler)))
                {
                    _lightmappedMarks.Add(surface.MaterialName);
                    foreach (var lightmap in markLightmaps.Values)
                        Prepare(surface, null, lightmap);
                    continue;
                }
                if (litMaterials?.Contains(surface.MaterialName) != true)
                {
                    Prepare(surface, null);
                    continue;
                }
                foreach (MapFxPlacement placement in placements)
                {
                    if (placement.Lighting is { } lighting && placement.Definition.Materials.Contains(surface.MaterialName))
                        Prepare(surface, lighting);
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void Prepare(XModelRenderSurface surface, MapFxLighting? lighting,
            MapRenderWorldMaterialSamplerBinding? lightmap = null)
        {
            var variant = new MapFxVariant(surface.MaterialName, lighting, lightmap?.RuntimeTextureIdentity?.Ordinal);
            if (_materials.ContainsKey(variant)) return;
            var passes = new List<MapFxDraw>();
            RenderState inherited = RenderState.Default;
            bool early = false;
            string? blocker = null;
            try
            {
                foreach (XModelRenderAuthoredPass packet in surface.AuthoredPasses.OrderBy(pass => pass.GroupPassIndex))
                {
                    inherited = MapPipelines.ResolveState(packet.State, inherited);
                    early |= inherited.DepthWriteEnabled || inherited.StencilEnabled;
                    MapRenderWorldMaterialSamplerBinding? probe = lighting?.Reflection;
                    var key = (packet, probe, variant.LightmapIndex);
                    if (!programs.TryGetValue(key, out var program))
                    {
                        MapRenderWorldMaterialSamplerBinding Resolve(MaterialSamplerBinding binding)
                        {
                            if (lightmap is not null && binding == FxMaterialSceneBuilder.MarkLightmapSampler)
                                return lightmap;
                            if (probe is not null && binding.ExternalResourceIdentity ==
                                XModelRenderAuthoredPass.ViewerReflectionProbeResourceIdentity)
                                return probe;
                            return new MapRenderWorldMaterialSamplerBinding(binding);
                        }
                        var samplers = packet.MaterialSamplers.Select(Resolve).ToArray();
                        // All streamed FX, including clipped world marks, use PreviewEnvironment's native XYZ placement.
                        program = materials.Prepare(packet.ShaderExecution, inherited, samplers,
                            0, world: false, processedDepthAvailable: true, resolvedPostSunAvailable: true, fx: true);
                        programs.Add(key, program);
                    }
                    if (program?.Inputs is not { Length: > 0 })
                    {
                        blocker = $"pass {packet.GroupPassIndex} ({packet.ShaderExecution.PixelProgram.Name}) could not prepare";
                        break;
                    }
                    bool ambient = MapMaterials.Lighting(packet.ShaderExecution) ==
                        MapRenderStaticInstanceLightingPayload.LightProbeAmbient;
                    Vector4 row = lighting is null ? Vector4.Zero : ambient ? lighting.Ambient : lighting.Coordinates;
                    passes.Add(new MapFxDraw(gpu, resources, packet, program, environment.Placement(row), row));
                }
            }
            catch
            {
                foreach (MapFxDraw draw in passes) draw.Dispose();
                throw;
            }
            if (blocker is null && early && passes.Any(draw => draw.SamplesDepth || draw.SamplesPostSun))
                blocker = "depth-writing or stencil pass also samples scene depth or color";
            if (blocker is not null || passes.Count != surface.AuthoredPasses.Count)
            {
                _diagnostics.Add($"FX material '{surface.MaterialName}': {blocker ?? "incomplete authored pass chain"}.");
                foreach (MapFxDraw draw in passes) draw.Dispose();
                return;
            }
            var group = passes.ToArray();
            _materials.Add(variant, (group, early));
            _streams.Add(variant, [group]);
        }
    }

    internal void Resize(GpuResources targets, Buffer* constants, TextureView* depth,
        TextureView* postSun, Sampler* sampler)
    {
        foreach (MapFxDraw draw in _streams.Values.SelectMany(groups => groups).SelectMany(group => group))
            draw.Resize(targets, constants, _viewModelFrame, depth, postSun, sampler);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void Update(RenderCamera camera, double timeMilliseconds, Matrix4x4? muzzle = null)
    {
        _simulation.BeginFrame();
        _early.Clear();
        _late.Clear();
        _viewModel.Clear();
        _streamUse.Clear();
        foreach (var run in _runs) run.Batch.Clear();
        _runCount = 0;
        Vector3 gameEye = RenderCoordinateConverter.RenderToGamePosition(camera.Position);
        for (int index = 0; index < _placements.Count; index++)
        {
            MapFxPlacement placement = _placements[index];
            placement.Definition.SampleAtTime(gameEye, placement.Origin, placement.Orientation,
                timeMilliseconds - placement.DelayMilliseconds, placement.RootLighting,
                (uint)placement.SourceIndex, _scratch, simulation: _simulation,
                attachment: placement.AttachedToMuzzle ? muzzle : null);
            AppendRuns(_scratch, placement.Lighting, false);
            if (_simulation.ViewModelBatches is { } viewModel)
                AppendRuns(viewModel, null, true);
        }

        for (int i = 0; i < _runCount; i++)
        {
            var (material, batch, viewModel) = _runs[i];
            var (prototypes, early) = _materials[material];
            int use = _streamUse.TryGetValue(material, out int prior) ? prior : 0;
            _streamUse[material] = use + 1;
            List<MapFxDraw[]> streams = _streams[material];
            if (use == streams.Count)
                streams.Add(prototypes.Select(draw => draw.CreateStream()).ToArray());
            MapFxDraw[] passes = streams[use];
            if (batch.Models.Count != 0 && (batch.Vertices.Count > 0 || !passes.All(draw => draw.InstancesModels)))
                batch.ExpandModels();
            ReadOnlySpan<FxPreviewVertex> source = CollectionsMarshal.AsSpan(batch.Vertices);
            if (passes.Any(draw => draw.NeedsTangent))
                source = _filter.WithTangents(source);
            if (source.IsEmpty && batch.Clouds.Count == 0 && batch.Models.Count == 0) continue;
            bool complete = true;
            foreach (MapFxDraw draw in passes)
            {
                if (draw.Update(source, batch, camera, out string blocker)) continue;
                complete = false;
                if (_runtimeBlockers.Add(material.Name))
                    _diagnostics.Add($"FX material '{material.Name}' could not upload sampled vertices: {blocker}.");
            }
            if (complete) (viewModel ? _viewModel : early ? _early : _late).AddRange(passes);
        }
    }

    private void AppendRuns(Dictionary<string, FxDrawBatch> batches, MapFxLighting? lighting, bool viewModel)
    {
        foreach (var (name, batch) in batches)
        {
            if (batch.IsEmpty) continue;
            if (_lightmappedMarks.Count > 0 && _lightmappedMarks.Contains(name))
            {
                AppendMarkRuns(name, CollectionsMarshal.AsSpan(batch.Vertices), viewModel);
                continue;
            }
            var material = new MapFxVariant(name, _litMaterials?.Contains(name) == true ? lighting : null);
            if (!_materials.ContainsKey(material)) continue;
            Run(material, viewModel).Append(batch);
        }
    }

    private void AppendMarkRuns(string name, ReadOnlySpan<FxPreviewVertex> vertices, bool viewModel)
    {
        // One projected mark can span surfaces on different lightmap pages.
        while (!vertices.IsEmpty)
        {
            byte? page = vertices[0].LightmapIndex;
            int count = 3;
            while (count < vertices.Length && vertices[count].LightmapIndex == page) count += 3;
            var variant = new MapFxVariant(name, null, page);
            if (_materials.ContainsKey(variant))
                Run(variant, viewModel).Vertices.AddRange(vertices[..count]);
            else if (_runtimeBlockers.Add(name))
                _diagnostics.Add($"FX material '{name}' has no prepared draw for receiver lightmap {page}.");
            vertices = vertices[count..];
        }
    }

    private FxDrawBatch Run(MapFxVariant material, bool viewModel)
    {
        if (_runCount == 0 || _runs[_runCount - 1].Material != material || _runs[_runCount - 1].ViewModel != viewModel)
        {
            if (_runCount == _runs.Count)
                _runs.Add((material, new FxDrawBatch(), viewModel));
            else
                _runs[_runCount] = (material, _runs[_runCount].Batch, viewModel);
            _runCount++;
        }
        return _runs[_runCount - 1].Batch;
    }

    internal void DrawViewModel(RenderPassEncoder* pass)
    {
        foreach (MapFxDraw draw in _viewModel) draw.Draw(pass, viewModel: true);
    }

    internal void DrawEarly(RenderPassEncoder* pass)
    {
        foreach (MapFxDraw draw in _early) draw.Draw(pass);
    }

    internal void DrawLate(RenderPassEncoder* pass)
    {
        foreach (MapFxDraw draw in _late) draw.Draw(pass);
    }

    public void Dispose()
    {
        foreach (MapFxDraw draw in _streams.Values.SelectMany(groups => groups).SelectMany(group => group))
            draw.Dispose();
    }
}
