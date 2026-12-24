using System.Numerics;
using System.Runtime.InteropServices;
using IW4.Game.Assets.Material;
using IW4.Radiant.Desktop.Materials;
using IW4.Render.Textures;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;
using Texture = Silk.NET.WebGPU.Texture;

namespace IW4.Radiant.Desktop.Rendering;

// The two Fourier axes share scratch images. Only the final R8 height chain
// survives as a sampled input to the camera pass.
internal sealed unsafe class SceneWaterSpectrum : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly GpuResources _resources;
    private readonly List<(nint Pipeline, nint Target, nint Bindings)> _passes = [];
    private readonly Buffer* _time;
    private float _lastUpdate = float.NegativeInfinity;

    internal TextureView* Height { get; }
    internal Sampler* Sampler { get; }
    internal TextureView* Foam { get; }

    internal SceneWaterSpectrum(GpuDevice gpu, MaterialSource source)
    {
        var water = source.Water ?? throw new ArgumentException("A water spectrum is required.", nameof(source));
        int size = water.M;
        if (size != water.N || size is < 4 or > 8192 || !BitOperations.IsPow2(size))
            throw new InvalidDataException("Expected a square power-of-two spectrum with 4 to 8192 samples per axis.");

        int length = size * size;
        if (water.H0X.Count != length || water.H0Y.Count != length || water.WTerm.Count != length)
            throw new InvalidDataException($"Expected {length} values per frequency channel.");

        _gpu = gpu;
        _resources = new GpuResources(gpu);
        try
        {
            var shader = _resources.CompileShader(SceneShader.Fullscreen("WaterSpectrum"));
            var spectrum = _resources.Image(size, size, TextureFormat.Rgba32float, 1,
                TextureUsage.TextureBinding | TextureUsage.CopyDst);
            var values = new Vector4[length];
            for (int i = 0; i < values.Length; i++)
                values[i] = new Vector4(water.H0X[i], water.H0Y[i], water.WTerm[i], 0);
            _resources.Write(spectrum, 0, size, size, size * sizeof(Vector4), MemoryMarshal.AsBytes(values.AsSpan()));

            const TextureUsage usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;
            var first = _resources.View(_resources.Image(size, size, TextureFormat.RG32float, 1, usage));
            var second = _resources.View(_resources.Image(size, size, TextureFormat.RG32float, 1, usage));
            _time = _resources.Buffer((ulong)sizeof(Vector4), BufferUsage.Uniform);
            var animated = SpectrumLayout(true);
            var sampled = SpectrumLayout(false);
            Add(Pipeline("evolve"u8, TextureFormat.RG32float), _resources.View(spectrum), first, _time);

            var transform = Pipeline("transform"u8, TextureFormat.RG32float);
            int bits = BitOperations.Log2((uint)size);
            for (int axis = 0; axis < 2; axis++)
            {
                for (int stage = 1; stage <= bits; stage++)
                {
                    Vector4 parameters = new(axis, 1 << stage, 32 - bits, 0);
                    Add(transform, first, second, _resources.Buffer((ulong)sizeof(Vector4), BufferUsage.Uniform, &parameters));
                    var next = first;
                    first = second;
                    second = next;
                }
            }

            var state = RsxSamplerDecoder.Decode(source.SamplerState);
            uint levels = state.MipFilter == TextureFilter.None ? 1 : (uint)bits + 1;
            Texture* image = _resources.Image(size, size, TextureFormat.R8Unorm, 1, usage, levels);
            Height = _resources.View(image, levels);
            Sampler = GpuTextures.CreateSampler(_resources, state);
            var previous = _resources.View(image);
            Add(Pipeline("luminance"u8, TextureFormat.R8Unorm), first, previous);
            if (levels > 1)
            {
                var reduce = Pipeline("downsample"u8, TextureFormat.R8Unorm);
                for (uint mip = 1; mip < levels; mip++)
                {
                    var next = _resources.View(image, baseMip: mip);
                    Add(reduce, previous, next);
                    previous = next;
                }
            }
            if (source.Ocean is not null && !string.IsNullOrEmpty(source.OceanFoamImagePath))
            {
                var material = new MaterialSource("foam", source.OceanFoamImagePath, false, MaterialSamplerState.FilterLinear);
                var (extent, pixels) = SceneMaterialTextures.Decode(material);
                var foam = _resources.Image(extent.Width, extent.Height, TextureFormat.Rgba8Unorm, 1,
                    TextureUsage.TextureBinding | TextureUsage.CopyDst);
                _resources.Write(foam, 0, extent.Width, extent.Height, extent.Width * 4, pixels);
                Foam = _resources.View(foam);
            }

            RenderPipeline* Pipeline(ReadOnlySpan<byte> entry, TextureFormat format) =>
                GpuPipeline.Create(gpu, _resources, shader, "vertexMain"u8, entry, [], format,
                    layout: format == TextureFormat.RG32float ? animated : sampled);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Automatic layouts require filterable float textures. The Fourier passes
    // read exact 32-bit texels with textureLoad, including on baseline adapters.
    private PipelineLayout* SpectrumLayout(bool withUniform)
    {
        var entries = stackalloc BindGroupLayoutEntry[2];
        entries[0] = new BindGroupLayoutEntry
        {
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.UnfilterableFloat,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform }
        };
        var bindings = new BindGroupLayoutDescriptor { Entries = entries, EntryCount = withUniform ? 2u : 1u };
        var group = _gpu.Api.DeviceCreateBindGroupLayout(_gpu.Device, &bindings);
        try
        {
            _gpu.Check();
            var descriptor = new PipelineLayoutDescriptor { BindGroupLayouts = &group, BindGroupLayoutCount = 1 };
            var layout = _gpu.Api.DeviceCreatePipelineLayout(_gpu.Device, &descriptor);
            _resources.Own(() => _gpu.Api.PipelineLayoutRelease(layout));
            _gpu.Check();
            return layout;
        }
        finally
        {
            _gpu.Api.BindGroupLayoutRelease(group);
        }
    }

    private void Add(RenderPipeline* pipeline, TextureView* source, TextureView* output, Buffer* settings = null)
    {
        Span<BindGroupEntry> entries = stackalloc BindGroupEntry[2];
        entries[0] = new BindGroupEntry { TextureView = source };
        if (settings != null)
            entries[1] = new BindGroupEntry { Binding = 1, Buffer = settings, Size = (ulong)sizeof(Vector4) };
        var group = _resources.Bind(pipeline, 0, entries[..(settings == null ? 1 : 2)]);
        _passes.Add(((nint)pipeline, (nint)output, (nint)group));
    }

    internal void Update(CommandEncoder* encoder, float seconds)
    {
        if (seconds >= _lastUpdate && seconds - _lastUpdate < 1f / 30)
            return;
        _lastUpdate = seconds;
        Vector4 time = new(seconds, 0, 0, 0);
        _gpu.Api.QueueWriteBuffer(_gpu.Queue, _time, 0, &time, (nuint)sizeof(Vector4));
        foreach (var (pipeline, output, group) in _passes)
            GpuPipeline.DrawFullscreen(_gpu.Api, encoder, (TextureView*)output, (RenderPipeline*)pipeline, (BindGroup*)group);
    }

    public void Dispose() => _resources.Dispose();
}
