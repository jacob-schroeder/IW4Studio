using IW4.Render.EditorPreview;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using static IW4.Render.WebGpu.Graphics.GpuPipeline;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapPipelines(GpuDevice gpu, GpuResources resources)
{
    private readonly ShaderModule* _shader = resources.Shader("Graphics.RsxTexture", "Maps.Placement", "Maps.Frame",
        "Maps.WorldLighting", "Maps.Map");
    private readonly Dictionary<RenderState, nint> _surfaces = [];
    private readonly Dictionary<RenderState, nint> _depth = [];
    private RenderPipeline* _sky;

    internal static RenderState? DepthState(MapRenderEditorDepthPrepassPlan? prepass) =>
        prepass is { Program: MapRenderEditorDepthPrepassProgram.TransformOnlyNull }
            ? ResolveState(prepass.State, RenderState.Default) : null;

    internal static RenderState ResolveState(RenderState state, RenderState inherited)
    {
        if (!state.HasState)
            state = RenderState.Default;
        if (state.PolygonOffsetMode == RenderPolygonOffsetMode.Inherit)
        {
            state = state with
            {
                PolygonOffsetMode = inherited.PolygonOffsetMode,
                PolygonOffsetFactor = inherited.PolygonOffsetFactor,
                PolygonOffsetUnits = inherited.PolygonOffsetUnits
            };
        }

        return state;
    }

    internal RenderPipeline* Depth(RenderState state)
    {
        if (_depth.TryGetValue(state, out nint pipeline))
            return (RenderPipeline*)pipeline;

        VertexAttribute position = Attribute(0, VertexFormat.Float32x3, 0);
        var vertices = new VertexBufferLayout
        {
            ArrayStride = MapRenderScene.TexturedVertexFloatCount * sizeof(float),
            AttributeCount = 1,
            Attributes = &position
        };
        VertexAttribute* rows = stackalloc VertexAttribute[4];
        RenderPipeline* depth = GpuPipeline.Create(gpu, resources, _shader, "depthVertex"u8, "depthFragment"u8,
            [vertices, Placements(rows, 4)], TextureFormat.Rgba8Unorm, state);
        _depth.Add(state, (nint)depth);
        return depth;
    }

    internal RenderPipeline* Surface(RenderState state)
    {
        if (_surfaces.TryGetValue(state, out nint existing))
            return (RenderPipeline*)existing;

        VertexAttribute* attributes = stackalloc VertexAttribute[9];
        attributes[0] = Attribute(0, VertexFormat.Float32x3, 0);
        for (uint layer = 0; layer < MapRenderScene.MaxColorLayerCount; layer++)
        {
            attributes[layer + 1] = Attribute(layer + 1, VertexFormat.Float32x2,
                MapRenderScene.TexturedPositionFloatCount + layer * MapRenderScene.TexturedUvFloatCount);
        }
        attributes[6] = Attribute(6, VertexFormat.Float32x4, MapRenderScene.TexturedBlendWeightOffset);
        attributes[7] = Attribute(7, VertexFormat.Float32x2, MapRenderScene.TexturedLightmapUvOffset);
        attributes[8] = Attribute(8, VertexFormat.Float32x3, MapRenderScene.TexturedNormalOffset);
        var vertices = new VertexBufferLayout
        {
            ArrayStride = MapRenderScene.TexturedVertexFloatCount * sizeof(float),
            AttributeCount = 9,
            Attributes = attributes
        };
        RenderPipeline* pipeline = CreateSurfacePipeline(vertices, state);
        _surfaces.Add(state, (nint)pipeline);
        return pipeline;
    }

    internal RenderPipeline* Sky()
    {
        if (_sky != null)
            return _sky;
        VertexAttribute position = Attribute(0, VertexFormat.Float32x3, 0);
        var vertices = new VertexBufferLayout
        {
            ArrayStride = MapRenderScene.VertexFloatCount * sizeof(float),
            AttributeCount = 1,
            Attributes = &position
        };
        _sky = GpuPipeline.Create(gpu, resources, _shader, "skyVertex"u8, "skyFragment"u8,
            [vertices], TextureFormat.Rgba8Unorm, RenderState.Default with { HasState = true, DepthWriteEnabled = false });
        return _sky;
    }

    internal RenderPipeline* Collision()
    {
        VertexAttribute* attributes = stackalloc VertexAttribute[2];
        attributes[0] = Attribute(0, VertexFormat.Float32x3, 0);
        attributes[1] = Attribute(1, VertexFormat.Float32x3, 3);
        var vertices = new VertexBufferLayout
        {
            ArrayStride = MapRenderScene.VertexFloatCount * sizeof(float),
            AttributeCount = 2,
            Attributes = attributes
        };
        return GpuPipeline.Create(gpu, resources, _shader, "solidVertex"u8, "solidFragment"u8,
            [vertices], TextureFormat.Rgba8Unorm, RenderState.Default, PrimitiveTopology.LineList);
    }

    private RenderPipeline* CreateSurfacePipeline(VertexBufferLayout vertices, RenderState state)
    {
        VertexAttribute* rows = stackalloc VertexAttribute[4];
        VertexAttribute* basis = stackalloc VertexAttribute[]
        {
            Attribute(13, VertexFormat.Float32x4, 0),
            Attribute(14, VertexFormat.Unorm8x4, 4),
            Attribute(15, VertexFormat.Unorm8x4, 5)
        };
        var surfaceBasis = new VertexBufferLayout
        {
            ArrayStride = (ulong)sizeof(MapSurfaceBasis),
            AttributeCount = 3,
            Attributes = basis
        };
        return GpuPipeline.Create(gpu, resources, _shader, "surfaceVertex"u8, "surfaceFragment"u8,
            [vertices, Placements(rows, 4), surfaceBasis], TextureFormat.Rgba8Unorm, state);
    }

    internal static VertexBufferLayout Placements(VertexAttribute* rows, uint rowCount, uint endLocation = 13)
    {
        for (uint row = 0; row < rowCount; row++)
            rows[row] = Attribute(endLocation - rowCount + row, VertexFormat.Float32x4, row * 4);
        return new VertexBufferLayout
        {
            ArrayStride = rowCount * 4 * sizeof(float),
            AttributeCount = rowCount,
            Attributes = rows,
            StepMode = VertexStepMode.Instance
        };
    }
}
