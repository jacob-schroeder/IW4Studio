using IW4.Game.Assets.Image;

namespace IW4.Render.Textures;

public static class CubeTextureDecoder
{
    public static bool TryDecode(
        GfxImageAsset image,
        IReadOnlyList<byte> payloadBytes,
        int width,
        int height,
        int mipCount,
        out DecodedCubeTexture decoded,
        out string reason)
    {
        decoded = default!;
        if (!GfxImageDecoder.TryDecodeCubeRgba(
                image,
                payloadBytes,
                width,
                height,
                mipCount,
                out DecodedRgbaGfxCube cube,
                out reason))
            return false;

        DecodedRgbaGfxImage top = cube.Faces[0][0];
        decoded = new DecodedCubeTexture(
            image.Name ?? "unnamed_cube",
            top.Format,
            cube.Faces.SelectMany(face => face).Any(mip => mip.HasTransparency),
            cube.Faces
                .Select(face => (IReadOnlyList<TextureMip>)face
                    .Select(mip => new TextureMip(mip.Width, mip.Height, mip.RgbaBytes))
                    .ToArray())
                .ToArray());
        return true;
    }
}
