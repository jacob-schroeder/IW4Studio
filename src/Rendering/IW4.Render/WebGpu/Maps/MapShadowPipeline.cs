using System.Numerics;
using IW4.Render.Geometry.Shadows;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using static IW4.Render.WebGpu.Graphics.GpuPipeline;
using Buffer = Silk.NET.WebGPU.Buffer;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Maps;

internal sealed unsafe class MapShadowPipeline
{
    private readonly RenderPipeline* _pipeline;
    private readonly BindGroup*[] _views;
    private readonly Dictionary<Texture, nint> _masks = new(ReferenceEqualityComparer.Instance);

    internal MapShadowPipeline(GpuDevice gpu, GpuResources resources, ShaderModule* shader,
        Buffer*[] projections, RenderState state, bool cutout)
    {
        VertexAttribute* attributes = stackalloc VertexAttribute[]
        {
            Attribute(0, VertexFormat.Float32x3, 0),
            Attribute(1, VertexFormat.Float32x4, MapRenderSunShadowCasterGeometry.CutoutColorOffset),
            Attribute(2, VertexFormat.Float32x2, MapRenderSunShadowCasterGeometry.CutoutUvOffset)
        };
        var vertices = new VertexBufferLayout
        {
            ArrayStride = (ulong)(cutout ? MapRenderSunShadowCasterGeometry.CutoutVertexFloatCount
                : MapRenderSunShadowCasterGeometry.OpaqueVertexFloatCount) * sizeof(float),
            AttributeCount = cutout ? 3u : 1u,
            Attributes = attributes
        };
        VertexAttribute* rows = stackalloc VertexAttribute[3];
        _pipeline = Create(gpu, resources, shader, cutout ? "cutoutVertex"u8 : "opaqueVertex"u8,
            cutout ? "testAlpha"u8 : "opaqueDepth"u8, [vertices, MapPipelines.Placements(rows, 3)],
            TextureFormat.Depth24Plus, state with { PolygonOffsetMode = RenderPolygonOffsetMode.Disabled });
        _views = new BindGroup*[projections.Length];
        for (int i = 0; i < projections.Length; i++)
        {
            _views[i] = resources.Bind(_pipeline, 0,
                [new BindGroupEntry { Buffer = projections[i], Size = (ulong)sizeof(MapShadowProjection) }]);
        }
    }

    internal BindGroup* Mask(GpuResources resources, GpuTextures textures, Texture? texture)
    {
        if (texture is null)
            return null;
        if (_masks.TryGetValue(texture, out nint existing))
            return (BindGroup*)existing;

        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[3];
        textures.Bind(entries, 0, texture);
        Vector4* constants = stackalloc Vector4[]
        {
            GpuTextures.ChannelSelectors(texture.RsxTextureCommandState),
            new Vector4(texture.DecodedSamplerState.MipLodBias, 0, 0, 0)
        };
        ulong size = 2 * (ulong)sizeof(Vector4);
        entries[2] = new BindGroupEntry
        {
            Binding = 2, Buffer = resources.Buffer(size, BufferUsage.Uniform, constants), Size = size
        };
        BindGroup* mask = resources.Bind(_pipeline, 1, entries);
        _masks.Add(texture, (nint)mask);
        return mask;
    }

    internal void Bind(WebGPU api, RenderPassEncoder* pass, int tile)
    {
        api.RenderPassEncoderSetPipeline(pass, _pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, _views[tile], 0, (uint*)null);
    }
}
