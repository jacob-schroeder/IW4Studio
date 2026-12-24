using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.Materials;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Radiant.Desktop.Rendering;

// Thumbnail workers and interactive orbit controls share one device. Keep only
// the current mesh resident so browsing a folder cannot pin every model.
internal sealed unsafe class SceneModelPreview : IDisposable
{
    private static readonly Lock Gate = new();
    private static SceneModelPreview? _shared;
    private readonly GpuDevice _gpu = new();
    private readonly GpuPreviewTarget _target;
    private readonly GpuResources _resources;
    private readonly GpuResources _images;
    private readonly GpuResources _model;
    private readonly RenderPipeline* _pipeline;
    private readonly Buffer* _view;
    private readonly BindGroup* _frame;
    private readonly Sampler* _sampler;
    private readonly List<(uint Start, uint Count, nint Group)> _draws = [];
    private WeakReference<XModelSource>? _source;
    private WeakReference<Delegate>? _resolver;
    private TextureView* _color;
    private TextureView* _depth;
    private Buffer* _vertices;
    private int _size;
    private const ulong ViewBytes = 4 * 4 * sizeof(float);

    private SceneModelPreview()
    {
        _resources = new GpuResources(_gpu);
        _images = new GpuResources(_gpu);
        _model = new GpuResources(_gpu);
        _target = new GpuPreviewTarget(_gpu);
        try
        {
            VertexAttribute* attributes = stackalloc VertexAttribute[4];
            var shader = _resources.CompileShader(SceneShader.Load("Model"));
            _pipeline = GpuPipeline.Create(_gpu, _resources, shader, "project"u8, "shade"u8,
                [SceneVertex.Layout(attributes)], TextureFormat.Rgba8Unorm, RenderState.Default);
            _sampler = _resources.CreateSampler(new SamplerDescriptor
            {
                AddressModeU = AddressMode.Repeat, AddressModeV = AddressMode.Repeat,
                MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, MaxAnisotropy = 1
            });
            _view = _resources.Buffer(ViewBytes, BufferUsage.Uniform);
            _frame = _resources.Bind(_pipeline, 0, [new BindGroupEntry { Buffer = _view, Size = ViewBytes }]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static byte[] Render(XModelSource source, int size, float yaw, float pitch, float zoom,
        Vector2 pan, XModelSource? framingSource,
        Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> texture)
    {
        if (size is < 1 or > GpuPreviewTarget.MaximumDimension)
            throw new ArgumentOutOfRangeException(nameof(size));
        lock (Gate)
        {
            var preview = _shared ??= new SceneModelPreview();
            if (preview._source?.TryGetTarget(out var cached) != true || !ReferenceEquals(cached, source) ||
                preview._resolver?.TryGetTarget(out var resolver) != true || !ReferenceEquals(resolver, texture))
                preview.Upload(source, texture);
            if (preview._size != size)
                preview.Resize(size);
            preview.SetView(source, framingSource ?? source, yaw, pitch, zoom, pan);
            return preview.ReadFrame();
        }
    }

    private void Upload(XModelSource source,
        Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> texture)
    {
        _source = null;
        _model.Dispose();
        _draws.Clear();
        var mesh = PreparedPreviewModelMesh.Build(source);
        if (mesh.Vertices.Length == 0)
            throw new InvalidDataException($"Model '{source.Name}' has no preview triangles.");
        fixed (SceneVertex* vertices = mesh.Vertices)
            _vertices = _model.Buffer((ulong)mesh.Vertices.Length * (ulong)sizeof(SceneVertex),
                BufferUsage.Vertex, vertices);
        foreach (var (material, start, count) in mesh.Batches)
        {
            var (width, height, pixels, state) = texture(material);
            var image = _model.Image(width, height, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.TextureBinding | TextureUsage.CopyDst);
            _model.Write(image, 0, width, height, width * 4, pixels);
            var flags = new Vector4((float)state.AlphaTest.GetValueOrDefault(), state.SupportsAlpha ? 1 : 0,
                state.IgnoresVertexColor ? 1 : 0, 0);
            ulong bytes = (ulong)sizeof(Vector4);
            var group = _model.Bind(_pipeline, 1, [
                new BindGroupEntry { TextureView = _model.View(image) },
                new BindGroupEntry { Binding = 1, Sampler = _sampler },
                new BindGroupEntry { Binding = 2, Buffer = _model.Buffer(bytes, BufferUsage.Uniform, &flags), Size = bytes }
            ]);
            _draws.Add(((uint)start, (uint)count, (nint)group));
        }
        _source = new WeakReference<XModelSource>(source);
        _resolver = new WeakReference<Delegate>(texture);
    }

    private void Resize(int size)
    {
        _images.Dispose();
        _size = 0;
        _color = _images.View(_images.Image(size, size, TextureFormat.Rgba8Unorm, _gpu.Samples, TextureUsage.RenderAttachment));
        _depth = _images.View(_images.Image(size, size, GpuPipeline.DepthFormat, _gpu.Samples, TextureUsage.RenderAttachment));
        _size = size;
    }

    private void SetView(XModelSource source, XModelSource framing, float yaw, float pitch, float zoom, Vector2 pan)
    {
        var (sinYaw, cosYaw) = MathF.SinCos(float.DegreesToRadians(yaw));
        var (sinPitch, cosPitch) = MathF.SinCos(float.DegreesToRadians(pitch));
        Vector3 eye = new(cosPitch * cosYaw, cosPitch * sinYaw, sinPitch);
        Vector3 right = new(-sinYaw, cosYaw, 0);
        Vector3 up = Vector3.Cross(eye, right);
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var vertex in framing.Document.Vertices)
        {
            Vector2 projected = new(Vector3.Dot(vertex.Position, right), Vector3.Dot(vertex.Position, up));
            min = Vector2.Min(min, projected);
            max = Vector2.Max(max, projected);
        }
        var center = (min + max) * 0.5f;
        float scale = 2 * zoom * Math.Max(1, _size - 12) / _size / Math.Max(0.001f, Math.Max(max.X - min.X, max.Y - min.Y));
        var bounds = source.Bounds;
        float range = Math.Max(0.001f, Vector3.Distance(bounds.Min, bounds.Max));
        Vector4* rows = stackalloc Vector4[4];
        rows[0] = new Vector4(right * scale, 2 * pan.X - center.X * scale);
        rows[1] = new Vector4(up * scale, -2 * pan.Y - center.Y * scale);
        rows[2] = new Vector4(-eye / range, 0.5f + Vector3.Dot((bounds.Min + bounds.Max) * 0.5f, eye) / range);
        rows[3] = new Vector4(Vector3.Normalize(eye + Vector3.UnitZ * 0.6f), 0);
        _gpu.Api.QueueWriteBuffer(_gpu.Queue, _view, 0, rows, (nuint)ViewBytes);
    }

    private byte[] ReadFrame()
    {
        _target.Render(_size, _size, Draw);
        _gpu.Drain();
        _gpu.Check();
        int pitch = _size * 4;
        var pixels = new byte[pitch * _size];
        if (!_target.TryRead((pointer, stride) =>
        {
            for (int y = 0; y < _size; y++)
                Marshal.Copy(pointer + y * stride, pixels, y * pitch, pitch);
        }))
            throw new InvalidOperationException("The model preview could not be read back.");
        return pixels;
    }

    private void Draw(CommandEncoder* encoder, TextureView* output, int width, int height)
    {
        var color = new RenderPassColorAttachment
        {
            View = _color, ResolveTarget = output, DepthSlice = WebGPU.DepthSliceUndefined,
            LoadOp = LoadOp.Clear, StoreOp = StoreOp.Discard
        };
        var depth = new RenderPassDepthStencilAttachment
        {
            View = _depth, DepthLoadOp = LoadOp.Clear, DepthClearValue = 1, DepthStoreOp = StoreOp.Discard,
            StencilLoadOp = LoadOp.Clear, StencilStoreOp = StoreOp.Discard
        };
        var descriptor = new RenderPassDescriptor
        {
            ColorAttachments = &color, ColorAttachmentCount = 1, DepthStencilAttachment = &depth
        };
        var api = _gpu.Api;
        var pass = api.CommandEncoderBeginRenderPass(encoder, &descriptor);
        api.RenderPassEncoderSetPipeline(pass, _pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, _frame, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, WebGPU.WholeSize);
        foreach (var (start, count, group) in _draws)
        {
            api.RenderPassEncoderSetBindGroup(pass, 1, (BindGroup*)group, 0, null);
            api.RenderPassEncoderDraw(pass, count, 1, start, 0);
        }
        api.RenderPassEncoderEnd(pass);
        api.RenderPassEncoderRelease(pass);
    }

    internal static void Shutdown()
    {
        lock (Gate)
        {
            _shared?.Dispose();
            _shared = null;
        }
    }

    public void Dispose()
    {
        _target.Dispose();
        _model.Dispose();
        _images.Dispose();
        _resources.Dispose();
        _gpu.Dispose();
    }
}
