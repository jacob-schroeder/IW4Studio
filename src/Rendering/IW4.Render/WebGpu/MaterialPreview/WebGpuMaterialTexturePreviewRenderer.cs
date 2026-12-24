using System.Numerics;
using IW4.Render.Textures;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.MaterialPreview;

internal sealed unsafe class WebGpuMaterialTexturePreviewRenderer : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly RenderPipeline* _twoDimensionalPipeline;
    private readonly RenderPipeline* _cubePipeline;
    private readonly RenderPipeline* _volumePipeline;
    private readonly Sampler* _sampler;
    private readonly Buffer* _uniforms;
    private GpuResources? _uploadResources;
    private RenderPipeline* _pipeline;
    private BindGroup* _bindings;
    private MaterialPreviewTexture? _texture;
    private Vector4 _swizzle;
    private bool _disposed;

    internal WebGpuMaterialTexturePreviewRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        _resources = new GpuResources(gpu);
        try
        {
            ShaderModule* shader = _resources.Shader(
                "Graphics.Fullscreen", "Graphics.RsxTexture", "Graphics.Checkerboard", "MaterialPreview.Texture");
            _twoDimensionalPipeline = GpuPipeline.Create(
                gpu, _resources, shader, "vertexMain"u8, "fragment2d"u8,
                [], TextureFormat.Rgba8Unorm);
            _cubePipeline = GpuPipeline.Create(
                gpu, _resources, shader, "vertexMain"u8, "fragmentCube"u8,
                [], TextureFormat.Rgba8Unorm);
            _volumePipeline = GpuPipeline.Create(
                gpu, _resources, shader, "vertexMain"u8, "fragmentVolume"u8,
                [], TextureFormat.Rgba8Unorm);
            _sampler = _resources.LinearSampler(maximumLod: 32);
            _uniforms = _resources.Buffer(64, BufferUsage.Uniform);
        }
        catch
        {
            _resources.Dispose();
            throw;
        }
    }

    internal void Upload(MaterialPreviewTexture texture, bool useSrgbReads)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Vector4 swizzle = GpuTextures.ChannelSelectors(texture.Source);
        var upload = new GpuResources(_gpu);
        try
        {
            TextureView* textureView = UploadLevels(upload, texture, useSrgbReads);
            RenderPipeline* pipeline = texture.Dimension switch
            {
                RenderTextureDimension.Texture2D => _twoDimensionalPipeline,
                RenderTextureDimension.TextureCube => _cubePipeline,
                RenderTextureDimension.Texture3D => _volumePipeline,
                _ => throw new NotSupportedException($"Unsupported texture dimension '{texture.Dimension}'.")
            };
            BindGroup* bindings = upload.Bind(pipeline, 0, [
                new BindGroupEntry { Buffer = _uniforms, Size = 64 },
                new BindGroupEntry { Binding = 1, Sampler = _sampler },
                new BindGroupEntry { Binding = 2 + (uint)texture.Dimension, TextureView = textureView }
            ]);
            ClearTexture();
            _uploadResources = upload;
            _pipeline = pipeline;
            _bindings = bindings;
            _texture = texture;
            _swizzle = swizzle;
        }
        catch
        {
            upload.Dispose();
            throw;
        }
    }

    private static TextureView* UploadLevels(GpuResources resources, MaterialPreviewTexture texture, bool srgb)
    {
        var levels = texture.Levels;
        var top = levels[0];
        bool cube = texture.Dimension == RenderTextureDimension.TextureCube;
        bool volume = texture.Dimension == RenderTextureDimension.Texture3D;
        uint count = (uint)levels.Count;
        var image = resources.Image(top.Width, top.Height,
            srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, count, cube ? 6u : (uint)top.Depth,
            volume ? TextureDimension.Dimension3D : TextureDimension.Dimension2D);
        for (int mip = 0; mip < levels.Count; mip++)
        {
            var level = levels[mip];
            resources.Write(image, mip, level.Width, level.Height, level.Width * 4,
                level.RgbaBytes.Span, depth: cube ? 6 : level.Depth);
        }

        TextureViewDimension dimension = texture.Dimension switch
        {
            RenderTextureDimension.TextureCube => TextureViewDimension.DimensionCube,
            RenderTextureDimension.Texture3D => TextureViewDimension.Dimension3D,
            _ => TextureViewDimension.Dimension2D
        };
        return resources.View(image, count, dimension);
    }

    internal void ClearTexture()
    {
        _texture = null;
        _pipeline = null;
        _bindings = null;
        _uploadResources?.Dispose();
        _uploadResources = null;
    }

    internal void Render(
        CommandEncoder* encoder,
        TextureView* colorView,
        int width,
        int height,
        int selectedMip,
        float yaw,
        float pitch,
        float zoom)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var attachment = new RenderPassColorAttachment
        {
            View = colorView,
            DepthSlice = WebGPU.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = _texture is null
                ? new Color(0, 0, 0, 0)
                : new Color(0.52, 0.52, 0.52, 1)
        };
        var passDescriptor = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &attachment
        };
        RenderPassEncoder* pass = _gpu.Api.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
        if (pass == null)
            throw new InvalidOperationException("WebGPU could not begin a texture preview render pass.");
        try
        {
            if (_texture is { } texture)
            {
                selectedMip = Math.Clamp(selectedMip, 0, texture.Levels.Count - 1);
                var level = texture.Levels[selectedMip];
                float maxExtent = Math.Max(Math.Max(level.Width, level.Height), level.Depth);
                int steps = Math.Clamp((int)MathF.Ceiling(maxExtent), 24, 256);
                Vector4* parameters = stackalloc Vector4[]
                {
                    new(width, height, level.Width, level.Height),
                    new(0.5f * level.Width / maxExtent, 0.5f * level.Height / maxExtent,
                        0.5f * level.Depth / maxExtent, selectedMip),
                    new(yaw, pitch, zoom, steps),
                    _swizzle
                };
                _gpu.Api.QueueWriteBuffer(_gpu.Queue, _uniforms, 0, parameters, 64);
                _gpu.Check();
                _gpu.Api.RenderPassEncoderSetPipeline(pass, _pipeline);
                _gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, _bindings, 0, null);
                _gpu.Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
            }
            _gpu.Api.RenderPassEncoderEnd(pass);
        }
        finally
        {
            _gpu.Api.RenderPassEncoderRelease(pass);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        ClearTexture();
        _resources.Dispose();
        _disposed = true;
    }
}
