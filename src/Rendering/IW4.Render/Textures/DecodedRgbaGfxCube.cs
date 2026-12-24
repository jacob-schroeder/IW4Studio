namespace IW4.Render.Textures;

internal readonly record struct DecodedRgbaGfxCube(
    IReadOnlyList<IReadOnlyList<DecodedRgbaGfxImage>> Faces);
