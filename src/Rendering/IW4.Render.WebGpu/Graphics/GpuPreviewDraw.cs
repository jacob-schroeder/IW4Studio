using Silk.NET.WebGPU;

namespace IW4.Render.WebGpu.Graphics;

internal unsafe delegate void GpuPreviewDraw(
    CommandEncoder* encoder,
    TextureView* colorView,
    int width,
    int height);
