using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

// The camera rig receives scene lighting, but never enters world bounds,
// shadow maps, reflection probes or the static geometry upload.
internal sealed unsafe class WalkPlayerBuffers(GpuDevice gpu, WalkPlayerPreview player) : IDisposable
{
    private readonly GpuResources _resources = new(gpu);
    private readonly List<SceneDraw> _draws = [];
    private readonly List<nint> _uniforms = [];
    private readonly DynamicSceneVertices _vertices = new(gpu);
    private double _sampleTime = double.NaN;
    private Vector3 _viewOrigin;

    internal ReadOnlySpan<SceneDraw> Draws => CollectionsMarshal.AsSpan(_draws);

    internal void Prepare(SceneRenderer renderer, ScenePipelines pipelines, SceneMaterialTextures textures)
    {
        RenderState previous = RenderState.Default;
        foreach (var batch in player.Batches.OrderBy(batch => player.Texture(batch.Material).Surface.IsBlended))
        {
            var texture = player.Texture(batch.Material);
            string key = "\0walk:" + batch.Material;
            textures.UploadRaw(key, texture.Width, texture.Height, texture.Pixels);
            var state = texture.Surface;
            var flags = new Vector4(1, renderer.PreviewLighting ? 1 : 0, (float)state.AlphaTest.GetValueOrDefault(), 0);
            var data = new DrawUniform(state, flags);
            var pipeline = pipelines.Camera(state, false, false, ref previous);
            Buffer* uniform = _resources.Buffer((ulong)sizeof(DrawUniform), BufferUsage.Uniform, &data);
            nint constants = ScenePipelines.BindDraw(_resources, pipeline, uniform);
            _uniforms.Add((nint)uniform);
            _draws.Add(new SceneDraw(key, batch.Start, batch.Count, false, false, false, false, state.SortKey,
                CompiledBspPreview.NoLightmap, 0, 0, null, (nint)pipeline, renderer.FrameGroup(pipeline),
                constants, 0, 0));
        }
    }

    internal void Update(Vector3 eye, Vector3 forward, double seconds, float motion, bool running)
    {
        if (_sampleTime != seconds)
        {
            _vertices.Upload(player.Sample(seconds, motion, running, out _viewOrigin));
            _sampleTime = seconds;
        }

        forward = Vector3.Normalize(forward);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        Vector3 up = Vector3.Cross(right, forward);
        var model = new Matrix4x4(
            forward.X, forward.Y, forward.Z, 0,
            -right.X, -right.Y, -right.Z, 0,
            up.X, up.Y, up.Z, 0,
            0, 0, 0, 1);
        model.Translation = eye - Vector3.TransformNormal(_viewOrigin, model);
        foreach (nint uniform in _uniforms)
            gpu.Api.QueueWriteBuffer(gpu.Queue, (Buffer*)uniform, 0, &model, (nuint)sizeof(Matrix4x4));
    }

    internal void Bind(RenderPassEncoder* pass) => _vertices.Bind(pass);

    public void Dispose()
    {
        _vertices.Dispose();
        _resources.Dispose();
    }
}
