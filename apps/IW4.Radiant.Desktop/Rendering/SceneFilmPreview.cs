using System.Numerics;
using Avalonia;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneFilmPreview : IDisposable
{
    private const int RowCount = 4;
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly GpuResources _bindings;
    private readonly RenderPipeline* _pipeline;
    private readonly Buffer* _settings;
    private TextureView* _input;
    private PixelSize _size;
    private BindGroup* _group;

    internal SceneFilmPreview(GpuDevice gpu)
    {
        _gpu = gpu;
        _resources = new GpuResources(gpu);
        _bindings = new GpuResources(gpu);
        try
        {
            var shader = _resources.CompileShader(SceneShader.Fullscreen("Film"));
            _pipeline = GpuPipeline.Create(gpu, _resources, shader, "vertexMain"u8, "applyFilm"u8,
                [], TextureFormat.Rgba8Unorm);
            _settings = _resources.Buffer((ulong)sizeof(Vector4) * RowCount, BufferUsage.Uniform);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Draw(CommandEncoder* encoder, TextureView* output, TextureView* input,
        PixelSize size, FilmPreview film, Vector4 underwater)
    {
        ulong bytes = (ulong)sizeof(Vector4) * RowCount;
        if (_input != input || _size != size)
        {
            _bindings.Dispose();
            _group = _bindings.Bind(_pipeline, 0, [
                new BindGroupEntry { TextureView = input },
                new BindGroupEntry { Binding = 1, Buffer = _settings, Size = bytes }
            ]);
            _input = input;
            _size = size;
        }

        Vector4* rows = stackalloc Vector4[RowCount];
        rows[0] = new Vector4(film.Brightness, film.Contrast, film.Desaturation, 0);
        rows[1] = new Vector4(film.LightTint, 0);
        rows[2] = new Vector4(film.DarkTint, 0);
        rows[3] = underwater;
        _gpu.Api.QueueWriteBuffer(_gpu.Queue, _settings, 0, rows, (nuint)bytes);
        GpuPipeline.DrawFullscreen(_gpu.Api, encoder, output, _pipeline, _group);
    }

    public void Dispose()
    {
        _bindings.Dispose();
        _resources.Dispose();
    }
}
