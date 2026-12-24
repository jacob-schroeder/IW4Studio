using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IW4.Render.WebGpu.Graphics;

namespace IW4.Desktop.Rendering;

internal static class GpuPreviewBitmap
{
    internal static PixelSize SizeFor(Size bounds, double scaling)
    {
        double width = Math.Max(1, Math.Ceiling(bounds.Width * scaling));
        double height = Math.Max(1, Math.Ceiling(bounds.Height * scaling));
        double scale = Math.Min(1, GpuPreviewTarget.MaximumDimension / Math.Max(width, height));
        return new PixelSize(Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal static unsafe WriteableBitmap Copy(WriteableBitmap? bitmap, PixelSize size, nint pixels, int stride)
    {
        if (bitmap?.PixelSize != size)
        {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        }

        using var target = bitmap.Lock();
        int rowBytes = checked(size.Width * 4);
        for (int row = 0; row < size.Height; row++)
        {
            byte* source = (byte*)pixels + row * stride;
            byte* destination = (byte*)target.Address + row * target.RowBytes;
            Buffer.MemoryCopy(source, destination, target.RowBytes, rowBytes);
        }
        return bitmap;
    }
}
