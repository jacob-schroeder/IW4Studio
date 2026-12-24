using System.Numerics;
using IW4.Render.Textures;
using Silk.NET.WebGPU;
using Image = Silk.NET.WebGPU.Texture;
using Texture = IW4.Render.Textures.Texture;

namespace IW4.Render.WebGpu.Graphics;

internal sealed unsafe class GpuTextures(GpuDevice gpu, GpuResources resources)
{
    private readonly Dictionary<Texture, nint> _views = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<RsxSamplerState, nint> _samplers = [];

    internal static Vector4 ChannelSelectors(RsxTextureCommandState state)
    {
        RsxTextureSwizzle selectors = RsxTextureSwizzleDecoder.Decode(state);
        return new Vector4((float)selectors.Red, (float)selectors.Green, (float)selectors.Blue, (float)selectors.Alpha);
    }

    internal void Bind(Span<BindGroupEntry> pair, uint binding, Texture texture)
    {
        if (!_views.TryGetValue(texture, out nint view))
        {
            view = (nint)Upload(texture);
            _views.Add(texture, view);
        }
        RsxSamplerState state = texture.DecodedSamplerState;
        if (!_samplers.TryGetValue(state, out nint sampler))
        {
            sampler = (nint)CreateSampler(resources, state);
            _samplers.Add(state, sampler);
        }
        Bind(pair, binding, (TextureView*)view, (Sampler*)sampler);
    }

    internal static void Bind(Span<BindGroupEntry> pair, uint binding, TextureView* view, Sampler* sampler)
    {
        pair[0] = new BindGroupEntry { Binding = binding, TextureView = view };
        pair[1] = new BindGroupEntry { Binding = binding + 1, Sampler = sampler };
    }

    internal static Sampler* CreateSampler(GpuResources resources, RsxSamplerState state)
    {
        static AddressMode Address(TextureAddressMode mode) =>
            mode == TextureAddressMode.Clamp ? AddressMode.ClampToEdge : AddressMode.Repeat;

        static FilterMode Filter(TextureFilter mode) =>
            mode is TextureFilter.Linear or TextureFilter.Anisotropic ? FilterMode.Linear : FilterMode.Nearest;

        var descriptor = new SamplerDescriptor
        {
            AddressModeU = Address(state.AddressU),
            AddressModeV = Address(state.AddressV),
            AddressModeW = Address(state.AddressW),
            MinFilter = Filter(state.MinFilter),
            MagFilter = Filter(state.MagFilter),
            MipmapFilter = Filter(state.MipFilter) == FilterMode.Linear
                ? MipmapFilterMode.Linear : MipmapFilterMode.Nearest,
            LodMaxClamp = state.MipFilter == TextureFilter.None ? 0 : 32,
            MaxAnisotropy = 1
        };
        if (descriptor.MinFilter == FilterMode.Linear && descriptor.MagFilter == FilterMode.Linear &&
            descriptor.MipmapFilter == MipmapFilterMode.Linear)
            descriptor.MaxAnisotropy = (ushort)Math.Clamp(state.MaxAnisotropy, 1, 16);

        return resources.CreateSampler(descriptor);
    }

    private TextureView* Upload(Texture texture)
    {
        bool cube = texture.Target == TextureTarget.TextureCube;
        bool srgb = texture.DecodedSamplerState.UsesSrgbReads;
        TextureFormat format = texture.PixelFormat == DecodedTexturePixelFormat.Rg16Float
            ? TextureFormat.RG16float
            : srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm;
        IReadOnlyList<TextureAuthoredSubresource> levels = texture.EffectiveAuthoredSubresources;
        int faceCount = cube ? 6 : 1;
        if (levels.Count / faceCount > texture.MipLevels.Count &&
            AuthoredTexturePayloadCapture.IsCompleteProvenChain(levels, texture.Target, texture.Width, texture.Height))
            return UploadAuthored(texture, levels, srgb, faceCount);

        if (!texture.HasCompleteDecodedPayload)
            throw new InvalidDataException($"No complete texture payload for '{texture.Name}'.");

        uint count = (uint)texture.MipLevels.Count + 1;
        Image* image = resources.Image(texture.Width, texture.Height, format, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, count, cube ? 6u : 1u);
        if (texture.CubeFaces is { } faces && cube)
        {
            for (int face = 0; face < faces.Count; face++)
                WriteFace(face, faces[face].RgbaBytes, faces[face].MipLevels);
        }
        else
        {
            WriteFace(0, texture.PixelBytes, texture.MipLevels);
        }
        return resources.View(image, count, cube ? TextureViewDimension.DimensionCube : TextureViewDimension.Dimension2D);

        void WriteFace(int face, byte[] pixels, IReadOnlyList<TextureMip> levels)
        {
            resources.Write(image, 0, texture.Width, texture.Height, texture.Width * 4, pixels, face);
            for (int i = 0; i < levels.Count; i++)
            {
                TextureMip level = levels[i];
                resources.Write(image, i + 1, level.Width, level.Height, level.Width * 4, level.PixelBytes, face);
            }
        }
    }

    private TextureView* UploadAuthored(
        Texture texture, IReadOnlyList<TextureAuthoredSubresource> levels, bool srgb, int faceCount)
    {
        uint mipCount = (uint)(levels.Count / faceCount);
        bool compressed = gpu.SupportsBc && texture.Width % 4 == 0 && texture.Height % 4 == 0;
        TextureFormat format = compressed
            ? BlockFormat(levels[0].BlockCompression, srgb)
            : srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm;
        Image* image = resources.Image(texture.Width, texture.Height, format, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, mipCount, (uint)faceCount);
        foreach (TextureAuthoredSubresource level in levels)
        {
            if (compressed)
            {
                // WebGPU copies whole physical BC blocks even for the final 2x2 and 1x1 mips.
                resources.Write(image, level.MipLevel, (level.Width + 3) & ~3, (level.Height + 3) & ~3,
                    level.RowPitchBytes, level.SharedPayload, level.FaceOrdinal, blockHeight: 4);
            }
            else
            {
                byte[] rgba = GfxImageDecoder.DecodeProvenAuthoredBc(
                    level.BlockCompression, level.Payload, level.Width, level.Height);
                resources.Write(image, level.MipLevel, level.Width, level.Height, level.Width * 4, rgba, level.FaceOrdinal);
            }
        }
        return resources.View(image, mipCount, faceCount == 6
            ? TextureViewDimension.DimensionCube : TextureViewDimension.Dimension2D);
    }

    private static TextureFormat BlockFormat(AuthoredBlockCompression format, bool srgb) => format switch
    {
        AuthoredBlockCompression.Bc1 => srgb ? TextureFormat.BC1RgbaUnormSrgb : TextureFormat.BC1RgbaUnorm,
        AuthoredBlockCompression.Bc2 => srgb ? TextureFormat.BC2RgbaUnormSrgb : TextureFormat.BC2RgbaUnorm,
        AuthoredBlockCompression.Bc3 => srgb ? TextureFormat.BC3RgbaUnormSrgb : TextureFormat.BC3RgbaUnorm,
        _ => throw new NotSupportedException($"Unsupported block format {format}.")
    };
}
