using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Radiant.Desktop.Materials;
using IW4.Render.EditorPreview;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneFxBuffers(GpuDevice gpu, SceneRenderer renderer, ScenePipelines pipelines) : IDisposable
{
    private readonly DynamicSceneVertices _vertices = new(gpu);
    private readonly GpuResources _uniforms = new(gpu);
    private readonly Dictionary<(string Material, nint Pipeline), SceneDraw> _materials = [];
    private readonly List<SceneVertex> _samples = [];
    private readonly SceneDrawOrder _order = new();
    private RenderState _previous;

    internal void BeginFrame()
    {
        _samples.Clear();
        _order.Clear();
        _previous = RenderState.Default;
    }

    internal void Add(string material, MaterialSource source, ReadOnlySpan<FxPreviewVertex> vertices, float opacity)
    {
        if (vertices.IsEmpty) return;
        var state = source.Surface;
        var pipeline = pipelines.Camera(state, false, false, ref _previous);
        var key = (material, (nint)pipeline);
        if (!_materials.TryGetValue(key, out var draw))
        {
            bool compiled = renderer.CompiledPreview is not null;
            var flags = new Vector4(1, renderer.PreviewLighting || compiled ? 1 : 0,
                (float)state.AlphaTest.GetValueOrDefault(), state.IgnoresVertexColor ? 1 : 0);
            var data = new DrawUniform(state, flags, source, renderer.PreviewMaterialShaders);
            data.Compiled.Z = compiled ? 0 : 1;
            var uniform = _uniforms.Buffer((ulong)sizeof(DrawUniform), BufferUsage.Uniform, &data);
            draw = new SceneDraw(material, 0, 0, false, false, false, false, state.SortKey,
                CompiledBspPreview.NoLightmap, 0, 0, null, (nint)pipeline, renderer.FrameGroup(pipeline),
                ScenePipelines.BindDraw(_uniforms, pipeline, uniform), 0, 0) { IsEffect = true };
            _materials.Add(key, draw);
        }
        int start = _samples.Count;
        foreach (ref readonly var vertex in vertices)
        {
            Vector4 color = vertex.Color;
            color.W *= opacity;
            _samples.Add(new SceneVertex(vertex.Position, vertex.Normal, vertex.Uv, color));
        }
        _order.Add(draw with { Start = start, Count = vertices.Length }, state, CollectionsMarshal.AsSpan(_samples));
    }

    internal SceneDrawOrder? Upload()
    {
        if (_samples.Count == 0) return null;
        _vertices.Upload(CollectionsMarshal.AsSpan(_samples));
        return _order;
    }

    internal void Bind(RenderPassEncoder* pass) => _vertices.Bind(pass);

    public void Dispose()
    {
        _vertices.Dispose();
        _uniforms.Dispose();
    }
}
