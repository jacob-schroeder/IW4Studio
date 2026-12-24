namespace IW4.Render.Textures;

internal readonly record struct DecodedRgbaGfxImage(
    string Name,
    int Width,
    int Height,
    string Format,
    bool HasTransparency,
    byte[] RgbaBytes);
