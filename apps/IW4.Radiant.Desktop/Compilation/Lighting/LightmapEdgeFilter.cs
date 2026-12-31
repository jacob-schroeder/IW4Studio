using System.Numerics;

namespace IW4.Radiant.Desktop.Compilation.Lighting;

internal readonly struct LightmapEdgeFilter
{
    private readonly int _first, _next, _stride;
    private readonly Vector4 _weights;

    internal LightmapEdgeFilter(Vector2 uv, int width, int stride)
    {
        Vector2 pixel = uv * width - new Vector2(.5f);
        int x = (int)pixel.X, y = (int)pixel.Y;
        // Two-pixel bake padding keeps this footprint inside its chart.
        if (x < 0 || x + 1 >= width || y < 1 || y + 1 >= width)
            throw new InvalidDataException("Terrain lightmap coordinates outside padded chart.");
        _stride = stride;
        _first = (y * width + x) * stride;
        _next = _first + width * stride;
        float u = pixel.X - x, v = pixel.Y - y;
        _weights = new Vector4((1-u)*(1-v), u*(1-v), (1-u)*v, u*v);
    }

    internal float Read(byte[] pixels, int channel) =>
        _weights.X * pixels[_first+channel] + _weights.Y * pixels[_first+_stride+channel] +
        _weights.Z * pixels[_next+channel] + _weights.W * pixels[_next+_stride+channel];

    internal void Adjust(byte[] pixels, int channel, float delta)
    {
        Vector4 adjustment = _weights * (.7f * delta / _weights.LengthSquared());
        Add(ref pixels[_first+channel], adjustment.X);
        Add(ref pixels[_first+_stride+channel], adjustment.Y);
        Add(ref pixels[_next+channel], adjustment.Z);
        Add(ref pixels[_next+_stride+channel], adjustment.W);
    }

    private static void Add(ref byte value, float delta) =>
        value = (byte)Math.Clamp(MathF.Round(value + delta), 0, 255);
}
