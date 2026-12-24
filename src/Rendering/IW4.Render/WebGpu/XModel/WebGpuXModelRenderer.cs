using IW4.Render.EditorPreview;
using IW4.Render.Execution;
using IW4.Render.Materials;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using Silk.NET.WebGPU;
using Group = IW4.Render.EditorPreview.MapRenderEditorDrawGroup<IW4.Render.WebGpu.XModel.PreviewPass>;

namespace IW4.Render.WebGpu.XModel;

internal sealed unsafe class WebGpuXModelRenderer(GpuDevice gpu) : IDisposable
{
    private readonly PreviewTargets _targets = new(gpu);
    private readonly GpuResources _resources = new(gpu);
    private readonly List<PreviewSurface> _surfaces = [];
    private Group[] _groups = [];
    private PreviewEnvironment? _environment;
    private FxPreviewBatches? _fx;
    private bool _disposed;

    internal XModelViewerUploadResult Upload(XModelRenderLod lod, bool fx = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        try
        {
            _environment = new PreviewEnvironment(_resources) { Outdoor = lod.Outdoor };
            var materials = new MapRsxMaterials(gpu, _resources, _environment);
            var diagnostics = new List<string>();
            var groups = new List<Group>(lod.Surfaces.Count);
            for (int ordinal = 0; ordinal < lod.Surfaces.Count; ordinal++)
            {
                var surface = lod.Surfaces[ordinal];
                var geometry = new PreviewSurface(gpu, _resources, surface, fx);
                _surfaces.Add(geometry);
                var group = PrepareGroup(ordinal, surface, geometry, materials, _environment, out string? blocker);
                if (group is null)
                    diagnostics.Add($"surface{surface.GeometrySurfaceIndex}:{surface.MaterialName}: {blocker}");
                else
                    groups.Add(group);
            }
            _groups = groups.ToArray();
            if (fx)
                _fx = new FxPreviewBatches(lod, _groups);
            return new XModelViewerUploadResult(groups.Count, lod.Surfaces.Count - groups.Count, diagnostics);
        }
        catch
        {
            Clear();
            throw;
        }
    }

    private static Group? PrepareGroup(int ordinal, XModelRenderSurface surface, PreviewSurface geometry,
        MapRsxMaterials materials, PreviewEnvironment environment, out string? blocker)
    {
        blocker = surface.AuthoredMaterialStatus;
        if (!surface.AuthoredGroupReady || surface.AuthoredPasses.Count == 0)
            return null;
        if (surface.Indices.Count == 0 || surface.Indices.Any(index => index >= surface.Positions.Count))
        {
            blocker = "Invalid surface indices";
            return null;
        }

        var packets = surface.AuthoredPasses.OrderBy(packet => packet.GroupPassIndex).ToArray();
        var programs = new MapSurfaceDraw[packets.Length];
        var states = new RenderState[packets.Length];
        RenderState state = RenderState.Default;
        for (int i = 0; i < packets.Length; i++)
        {
            var packet = packets[i];
            var execution = packet.ShaderExecution;
            if (packet.GroupId != packets[0].GroupId || packet.GroupPassIndex != i ||
                execution.Purpose != ShaderExecutionPurpose.CameraColor ||
                !execution.VertexInputPayloadReady || packet.RsxVertexInputs.Length == 0)
            {
                blocker = $"Invalid camera pass or vertex payload at pass {i}";
                return null;
            }

            state = MapPipelines.ResolveState(packet.State, state);
            states[i] = state;
            var samplers = packet.MaterialSamplers
                .Select(binding => new MapRenderWorldMaterialSamplerBinding(binding)).ToArray();
            var program = materials.Prepare(execution, state, samplers, 0, world: false, processedDepthAvailable: true, fx: geometry.IsFx);
            if (program is null)
            {
                blocker = execution.RendererBlockers.Count == 0
                    ? $"WebGPU cannot prepare pass {i} ({execution.PixelProgram.Name})"
                    : string.Join('|', execution.RendererBlockers);
                return null;
            }
            programs[i] = program;
        }

        // Skinning and FX may only update complete authored groups.
        var passes = new PreviewPass[packets.Length];
        for (int i = 0; i < packets.Length; i++)
            passes[i] = new PreviewPass(geometry, packets[i], programs[i], environment);

        blocker = null;
        var classification = MapRenderEditorDrawBucketClassifier.Classify(states);
        return surface.Bounds.IsValid
            ? Group.FromBounds(ordinal, classification, passes, surface.Bounds)
            : Group.FromExplicitDepth(ordinal, classification, passes, 0);
    }

    internal string? UpdateAnimationPose(XAnimPreviewPose? pose)
    {
        string? firstFailure = null;
        foreach (PreviewSurface surface in _surfaces)
        {
            string? failure = surface.UpdatePose(pose);
            firstFailure ??= failure;
        }
        return firstFailure;
    }

    internal void Render(CommandEncoder* encoder, TextureView* target, int width, int height,
        RenderCamera camera, float materialTimeSeconds, bool studioEnvironmentEnabled,
        bool showWireframe, bool showCollision, bool useCheckerboard)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _environment?.SetStudio(studioEnvironmentEnabled);
        _targets.Update(camera, width, height, materialTimeSeconds, _groups, _environment?.Outdoor);
        var queue = MapRenderEditorDrawQueueSorter.SortImmutableFrame(_groups, camera.Position, camera.Forward);
        _targets.Render(encoder, target, new Color(0.20, 0.21, 0.23, 1), useCheckerboard, queue,
            showWireframe || showCollision ? _surfaces : null, showCollision && !showWireframe);
    }

    internal IReadOnlyList<string> RenderFx(CommandEncoder* encoder, TextureView* target, int width, int height,
        RenderCamera camera, float materialTimeSeconds, Dictionary<string, FxDrawBatch> samples)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var fx = _fx ?? throw new InvalidOperationException("Upload FX materials before rendering the effect.");
        _environment?.SetStudio(true);
        _targets.Update(camera, width, height, materialTimeSeconds, _groups, _environment?.Outdoor);
        fx.Update(samples, camera);
        _targets.Render(encoder, target, new Color(0.07, 0.08, 0.095, 1), fx.UseCheckerboard, fx.Queue, null, false);
        return fx.Diagnostics;
    }

    private void Clear()
    {
        _targets.Reset();
        _fx = null;
        _groups = [];
        _environment = null;
        foreach (PreviewSurface surface in _surfaces)
            surface.Dispose();
        _surfaces.Clear();
        _resources.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Clear();
        _targets.Dispose();
        _disposed = true;
    }
}
