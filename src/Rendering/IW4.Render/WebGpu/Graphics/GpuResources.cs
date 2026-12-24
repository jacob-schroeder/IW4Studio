using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Graphics;

// A scope has one lifetime, such as a scene, a texture upload or a set of resize targets.
// Releasing the application's references does not invalidate in-flight queue work.
internal sealed unsafe class GpuResources(GpuDevice gpu) : IDisposable
{
    private readonly Stack<Action> _release = new();
    private WebGPU Api => gpu.Api;

    internal void Own(Action release) => _release.Push(release);

    internal Buffer* Buffer(ulong bytes, BufferUsage usage, void* values = null)
    {
        var descriptor = new BufferDescriptor { Size = bytes, Usage = usage | BufferUsage.CopyDst };
        Buffer* buffer = Api.DeviceCreateBuffer(gpu.Device, &descriptor);
        if (buffer == null)
            throw new InvalidOperationException("WebGPU could not allocate a Buffer.");
        Own(() => Api.BufferRelease(buffer));
        gpu.Check();
        if (values != null)
            Api.QueueWriteBuffer(gpu.Queue, buffer, 0, values, (nuint)bytes);
        return buffer;
    }

    internal Texture* Image(
        int width, int height, TextureFormat format, uint samples, TextureUsage usage,
        uint levels = 1, uint depth = 1, TextureDimension dimension = TextureDimension.Dimension2D)
    {
        var descriptor = new TextureDescriptor
        {
            Format = format,
            Size = new Extent3D((uint)width, (uint)height, depth),
            Usage = usage,
            Dimension = dimension,
            MipLevelCount = levels,
            SampleCount = samples
        };
        Texture* texture = Api.DeviceCreateTexture(gpu.Device, &descriptor);
        if (texture == null)
            throw new InvalidOperationException("WebGPU could not allocate a Texture.");
        Own(() => Api.TextureRelease(texture));
        gpu.Check();
        return texture;
    }

    internal TextureView* View(
        Texture* texture, uint levels = 1, TextureViewDimension dimension = TextureViewDimension.Dimension2D,
        TextureAspect aspect = TextureAspect.All, uint baseMip = 0, uint layer = 0)
    {
        var descriptor = new TextureViewDescriptor
        {
            Dimension = dimension,
            BaseMipLevel = baseMip,
            BaseArrayLayer = layer,
            MipLevelCount = levels,
            ArrayLayerCount = dimension == TextureViewDimension.DimensionCube ? 6u : 1u,
            Aspect = aspect
        };
        TextureView* view = Api.TextureCreateView(texture, &descriptor);
        if (view == null)
            throw new InvalidOperationException("WebGPU could not allocate a TextureView.");
        Own(() => Api.TextureViewRelease(view));
        gpu.Check();
        return view;
    }

    internal Sampler* LinearSampler(float maximumLod = 0, CompareFunction compare = CompareFunction.Undefined)
    {
        var descriptor = new SamplerDescriptor
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Linear,
            Compare = compare,
            LodMaxClamp = maximumLod,
            MaxAnisotropy = 1
        };
        return CreateSampler(descriptor);
    }

    internal Sampler* CreateSampler(SamplerDescriptor descriptor)
    {
        Sampler* sampler = Api.DeviceCreateSampler(gpu.Device, &descriptor);
        if (sampler == null)
            throw new InvalidOperationException("WebGPU could not create a texture sampler.");
        Own(() => Api.SamplerRelease(sampler));
        gpu.Check();
        return sampler;
    }

    internal void Write(
        Texture* image, int mip, int width, int height, int pitch, ReadOnlySpan<byte> bytes,
        int layer = 0, int depth = 1, int blockHeight = 1)
    {
        var extent = new Extent3D((uint)width, (uint)height, (uint)depth);
        var destination = new ImageCopyTexture
        {
            Texture = image,
            MipLevel = (uint)mip,
            Origin = new Origin3D(0, 0, (uint)layer)
        };
        var layout = new TextureDataLayout
        {
            BytesPerRow = (uint)pitch,
            RowsPerImage = (uint)(height / blockHeight)
        };
        fixed (byte* pixels = bytes)
            Api.QueueWriteTexture(gpu.Queue, &destination, pixels, (nuint)bytes.Length, &layout, &extent);
        gpu.Check();
    }

    internal BindGroup* Bind(RenderPipeline* pipeline, uint index, ReadOnlySpan<BindGroupEntry> entries)
    {
        BindGroupLayout* layout = Api.RenderPipelineGetBindGroupLayout(pipeline, index);
        try
        {
            fixed (BindGroupEntry* bindings = entries)
            {
                var descriptor = new BindGroupDescriptor
                {
                    Layout = layout,
                    EntryCount = (nuint)entries.Length,
                    Entries = bindings
                };
                BindGroup* group = Api.DeviceCreateBindGroup(gpu.Device, &descriptor);
                if (group == null)
                    throw new InvalidOperationException("WebGPU could not allocate a BindGroup.");
                Own(() => Api.BindGroupRelease(group));
                gpu.Check();
                return group;
            }
        }
        finally
        {
            Api.BindGroupLayoutRelease(layout);
        }
    }

    internal ShaderModule* Shader(params ReadOnlySpan<string> modules) =>
        CompileShader(ShaderSource(modules));

    internal static string ShaderSource(params ReadOnlySpan<string> modules)
    {
        var source = new StringBuilder();
        foreach (string module in modules)
        {
            string resource = $"IW4.Render.WebGpu.{module}.wgsl";
            using Stream stream = typeof(GpuResources).Assembly.GetManifestResourceStream(resource)
                ?? throw new FileNotFoundException(resource);
            using var reader = new StreamReader(stream);
            source.AppendLine(reader.ReadToEnd());
        }
        return source.ToString();
    }

    internal ShaderModule* CompileShader(string source)
    {
        nint code = Marshal.StringToCoTaskMemUTF8(source);
        try
        {
            var wgsl = new ShaderModuleWGSLDescriptor
            {
                Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor },
                Code = (byte*)code
            };
            var descriptor = new ShaderModuleDescriptor { NextInChain = &wgsl.Chain };
            ShaderModule* module = Api.DeviceCreateShaderModule(gpu.Device, &descriptor);
            if (module == null)
                throw new InvalidOperationException("WebGPU could not allocate a ShaderModule.");
            Own(() => Api.ShaderModuleRelease(module));
            gpu.Check();
            return module;
        }
        finally
        {
            Marshal.FreeCoTaskMem(code);
        }
    }

    public void Dispose()
    {
        while (_release.TryPop(out Action? release))
            release();
    }
}
