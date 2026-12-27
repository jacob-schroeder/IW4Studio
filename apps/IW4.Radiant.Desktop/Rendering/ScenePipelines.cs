using System.Numerics;
using IW4.Formats.SourceFormat.Material;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class ScenePipelines
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly ShaderModule* _shader;
    private readonly Dictionary<(RenderState State, bool Terrain), nint> _surfaces = [];
    private readonly RenderPipeline* _lines;

    internal RenderPipeline* Sun { get; }
    internal RenderPipeline* Local { get; }

    internal ScenePipelines(GpuDevice gpu, GpuResources resources)
    {
        _gpu = gpu;
        _resources = resources;
        _shader = resources.CompileShader(GpuResources.ShaderSource("Graphics.RsxTexture", "Maps.WorldLighting") +
            SceneShader.Load("Scene", "Water", "Terrain"));
        Sun = Create("sun_vs"u8, "sun_fs"u8, TextureFormat.Depth24Plus, RenderState.Default with
        {
            HasState = true,
            PolygonOffsetMode = RenderPolygonOffsetMode.Explicit,
            PolygonOffsetFactor = 1,
            PolygonOffsetUnits = 1
        });
        Local = Create("local_vs"u8, "local_fs"u8, TextureFormat.Depth24Plus, RenderState.Default);
        _lines = Create("vs"u8, "fs"u8, TextureFormat.Rgba8Unorm,
            RenderState.Default with { HasState = true, DepthWriteEnabled = false }, PrimitiveTopology.LineList);
    }

    internal RenderPipeline* Camera(MaterialSurfaceState surface, bool lines, bool terrain, ref RenderState previous)
    {
        if (lines) return _lines;
        // The viewport clears to opaque. Material alpha controls coverage and
        // blending inside the scene, never opacity over the editor background.
        RenderState state = RenderStateDecoder.DecodePreview(surface) with { ColorMask = RsxColorMask.Rgb };
        if (state.PolygonOffsetMode == RenderPolygonOffsetMode.Inherit)
        {
            state = state with
            {
                PolygonOffsetMode = previous.PolygonOffsetMode,
                PolygonOffsetFactor = previous.PolygonOffsetFactor,
                PolygonOffsetUnits = previous.PolygonOffsetUnits
            };
        }
        previous = state;
        if (!_surfaces.TryGetValue((state, terrain), out nint pipeline))
        {
            pipeline = (nint)Create("vs"u8, terrain ? "terrain_fs"u8 : "fs"u8, TextureFormat.Rgba8Unorm, state);
            _surfaces.Add((state, terrain), pipeline);
        }
        return (RenderPipeline*)pipeline;
    }

    internal static nint BindDraw(GpuResources resources, RenderPipeline* pipeline, Silk.NET.WebGPU.Buffer* buffer) =>
        (nint)resources.Bind(pipeline, 2, [new BindGroupEntry { Buffer = buffer, Size = (ulong)sizeof(DrawUniform) }]);

    private RenderPipeline* Create(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> fragment, TextureFormat format,
        RenderState state, PrimitiveTopology topology = PrimitiveTopology.TriangleList)
    {
        VertexAttribute* attributes = stackalloc VertexAttribute[5];
        VertexAttribute uv = GpuPipeline.Attribute(4, VertexFormat.Float32x2, 0);
        var lightmap = new VertexBufferLayout
        {
            ArrayStride = (ulong)sizeof(Vector2),
            StepMode = VertexStepMode.Vertex,
            AttributeCount = 1,
            Attributes = &uv
        };
        return GpuPipeline.Create(_gpu, _resources, _shader, vertex, fragment,
            [SceneVertex.Layout(attributes, terrain: true), lightmap], format, state, topology, samples: 1);
    }
}
