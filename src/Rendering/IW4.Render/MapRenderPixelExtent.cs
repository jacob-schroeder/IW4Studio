namespace IW4.Render;

/// <summary>
/// A positive pixel extent. The type prevents logical window dimensions and
/// physical framebuffer dimensions from being passed as unlabelled integer
/// pairs at renderer boundaries.
/// </summary>
public readonly record struct MapRenderPixelExtent
{
    public MapRenderPixelExtent(int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    internal float AspectRatio => (float)Width / Height;

    public override string ToString() => $"{Width}x{Height}";
}
