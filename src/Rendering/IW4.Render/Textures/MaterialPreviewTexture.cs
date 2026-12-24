using IW4.Formats.SourceFormat.Image;
using IW4.Game.Assets.Image;

namespace IW4.Render.Textures;

// The material editor and WebGPU share the decoder's mip-major RGBA storage.
// Each cube level contains six contiguous faces, each volume level its Z slices.
public sealed class MaterialPreviewTexture
{
    internal MaterialPreviewTexture(RenderTextureDimension dimension, RsxTextureCommandState source,
        IReadOnlyList<ImageSourceMipLevel> levels)
    {
        if (levels.Count == 0)
            throw new InvalidDataException("Material preview requires at least one mip.");

        var top = levels[0];
        if (dimension == RenderTextureDimension.TextureCube && top.Width != top.Height)
            throw new InvalidDataException("Cubemap faces must be square.");
        int depth = dimension == RenderTextureDimension.Texture3D ? top.Depth : 1;
        int width = top.Width;
        int height = top.Height;
        if (width <= 0 || height <= 0 || depth <= 0)
            throw new InvalidDataException($"Invalid texture dimensions {width}x{height}x{depth}.");

        FullMipCount = GfxImagePixelLayout.ComputeFullMipCount(width, height, depth);
        if (levels.Count > FullMipCount)
            throw new InvalidDataException($"Texture supports at most {FullMipCount} mip levels.");

        for (int mip = 0; mip < levels.Count; mip++)
        {
            var level = levels[mip];
            int layers = dimension == RenderTextureDimension.TextureCube ? 6 : depth;
            if (level.Width != width || level.Height != height || level.Depth != depth ||
                level.RgbaBytes.Length != checked(width * height * layers * 4))
                throw new InvalidDataException($"Mip {mip} requires {width}x{height} RGBA pixels in {layers} layer(s).");

            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }

        Dimension = dimension;
        Source = source;
        Levels = levels;
    }

    internal RenderTextureDimension Dimension { get; }
    internal RsxTextureCommandState Source { get; }
    internal IReadOnlyList<ImageSourceMipLevel> Levels { get; }
    internal int FullMipCount { get; }
}
