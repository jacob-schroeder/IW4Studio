using System.Numerics;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Codecs.GfxMap;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.Materials;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneReflections(GpuDevice gpu) : IDisposable
{
    private const int Edge = GfxReflectionProbeCodec.ReflectionProbeEdgeLength;
    private readonly GpuResources _images = new(gpu);
    private readonly Dictionary<byte, nint> _views = [];

    internal TextureView* View(byte probe) => (TextureView*)_views.GetValueOrDefault(probe);

    // Only split ocean tessellation where the authored probe actually changes.
    internal static IEnumerable<(int Start, int Count, byte Probe)> Ranges(SceneGeometry scene,
        int start, int count, IReadOnlyList<GfxReflectionProbe> probes)
    {
        int end = start + count;
        byte previous = 0;
        for (int index = start; index < end; index += 3)
        {
            if (!scene.SurfaceCenters.TryGetValue(index, out Vector3 center))
                center = SceneVertex.TriangleCenter(scene.Vertices, index);
            byte probe = BrushRenderCompiler.NearestProbe(center, probes);
            if (previous != probe && index > start)
            {
                yield return (start, index - start, previous);
                start = index;
            }
            previous = probe;
        }
        if (end > start) yield return (start, end - start, previous);
    }

    internal void Capture(CommandEncoder* encoder, SceneRenderer scene, Buffer* frameBuffer, FrameUniform camera,
        IReadOnlyList<GfxReflectionProbe> probes, IReadOnlyList<SceneDraw> draws,
        Func<string, MaterialSource?>? resolve)
    {
        Dispose();
        if (probes.Count <= 1) return;
        using var scratch = new GpuResources(gpu);
        var depth = scratch.View(scratch.Image(Edge, Edge, GpuPipeline.DepthFormat, 1, TextureUsage.RenderAttachment));
        const float scale = (Edge - 1f) / Edge;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, 0.01f, float.PositiveInfinity);
        projection.M11 = projection.M22 = scale;
        FrameUniform frame = camera;
        frame.FogEnabledMaxSun.X = 0;
        frame.CubicClip.W = -1;
        foreach (var draw in draws)
        {
            byte index = draw.ReflectionProbeIndex;
            if (!draw.Water || index == 0 || _views.ContainsKey(index)) continue;
            var probe = probes[index];
            var origin = new Vector3(probe.OffsetX, probe.OffsetY, probe.OffsetZ);
            frame.EyeFogStart = new Vector4(origin, 0);
            var cube = _images.Image(Edge, Edge, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding, depth: 6);
            for (uint face = 0; face < GfxReflectionProbeCodec.ReflectionProbeFaceCount; face++)
            {
                frame.ViewProjection = CubeView(origin, (int)face) * projection;
                SelectFrame(frame);
                scene.DrawScene(encoder, scratch.View(cube, layer: face), resolve, depth);
            }
            _views.Add(index, (nint)_images.View(cube, dimension: TextureViewDimension.DimensionCube));
        }
        SelectFrame(camera);

        // Queue writes land before the entire submission. Encoded copies keep
        // each face's uniforms ordered with its pass and reuse camera bindings.
        void SelectFrame(FrameUniform value)
        {
            ulong size = (ulong)sizeof(FrameUniform);
            var source = scratch.Buffer(size, BufferUsage.CopySrc, &value);
            gpu.Api.CommandEncoderCopyBufferToBuffer(encoder, source, 0, frameBuffer, 0, size);
        }
    }

    internal static Matrix4x4 CubeView(Vector3 origin, int face)
    {
        (Vector3 direction, Vector3 up) = face switch
        {
            0 => (Vector3.UnitX, -Vector3.UnitY),
            1 => (-Vector3.UnitX, -Vector3.UnitY),
            2 => (Vector3.UnitY, Vector3.UnitZ),
            3 => (-Vector3.UnitY, -Vector3.UnitZ),
            4 => (Vector3.UnitZ, -Vector3.UnitY),
            _ => (-Vector3.UnitZ, -Vector3.UnitY)
        };
        return Matrix4x4.CreateTranslation(-origin) *
            Matrix4x4.CreateLookAt(Vector3.Zero, direction, up);
    }

    public void Dispose()
    {
        _views.Clear();
        _images.Dispose();
    }
}
