using IW4.Game.Assets.Image;

namespace IW4.Render.Textures;

internal static class TextureSamplerShapeClassifier
{
    internal static TextureSamplerShape ClassifyMaterialImage(GfxImageAsset? image)
    {
        if (image is null)
            return TextureSamplerShape.Unknown;
        if (GfxImagePixelLayout.IsTwoDimensional(image))
            return TextureSamplerShape.TwoDimensional;
        return GfxImagePixelLayout.IsCube(image) &&
            image.Width != 0 && image.Width == image.Height
                ? TextureSamplerShape.Cube
                : TextureSamplerShape.Unknown;
    }
}
