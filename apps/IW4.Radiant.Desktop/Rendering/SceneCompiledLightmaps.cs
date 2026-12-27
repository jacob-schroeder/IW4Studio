using IW4.Game.Codecs.GfxMap;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneCompiledLightmaps(GpuDevice gpu) : IDisposable
{
    private readonly GpuResources _images = new(gpu);
    private readonly Dictionary<(int Index, bool Visibility), nint> _views = [];
    private CompiledBspPreview? _preview;
    private TextureView* _white;
    private Sampler* _sampler;
    private Sampler* _probeSampler;

    internal Sampler* ProbeSampler
    {
        get
        {
            if (_probeSampler == null)
                _probeSampler = _images.LinearSampler(GfxReflectionProbeCodec.ReflectionProbeMipCount - 1);
            return _probeSampler;
        }
    }

    internal Sampler* Sampler
    {
        get
        {
            if (_sampler == null)
                _sampler = _images.LinearSampler();
            return _sampler;
        }
    }

    internal void Load(CompiledBspPreview? preview)
    {
        if (ReferenceEquals(_preview, preview))
            return;
        Dispose();
        _preview = preview;
    }

    internal int Mode(int index, byte primaryIndex)
    {
        if (_preview is null || index == CompiledBspPreview.NoLightmap)
            return 0;
        if ((uint)index >= (uint)_preview.DiffuseLightmaps.Count || _preview.DiffuseLightmaps[index] is null)
            return 2;
        bool primary = primaryIndex != 0 && (_preview.HasNativeLightmaps || _preview.SunDataError is null) &&
            _preview.SunVisibilityLightmaps[index] is not null &&
            (_preview.DirectionalSuns.ContainsKey(primaryIndex) || _preview.PrimaryLocalLights.ContainsKey(primaryIndex));
        return primary ? 3 : 1;
    }

    internal TextureView* Diffuse(int index) =>
        Mode(index, 0) == 1 ? Plane(index, false) : White();

    internal TextureView* SunVisibility(int index, byte primaryIndex) =>
        Mode(index, primaryIndex) == 3 ? Plane(index, true) : White();

    private TextureView* White()
    {
        if (_white == null)
            _white = Upload(1, 1, TextureFormat.Rgba8Unorm, [255, 255, 255, 255]);
        return _white;
    }

    private TextureView* Plane(int index, bool visibility)
    {
        if (_views.TryGetValue((index, visibility), out nint view))
            return (TextureView*)view;
        var planes = visibility ? _preview?.SunVisibilityLightmaps : _preview?.DiffuseLightmaps;
        if (planes?[index] is not { } pixels)
            throw new InvalidDataException($"Compiled lightmap {index} has no image for the requested plane.");
        var image = visibility
            ? Upload(GfxLightmapCodec.PrimaryWidth, GfxLightmapCodec.PrimaryHeight, TextureFormat.R8Unorm, pixels)
            : Upload(GfxLightmapCodec.SecondaryWidth, _preview?.HasNativeLightmaps == true
                ? GfxLightmapCodec.SecondaryHeight : GfxLightmapCodec.SecondaryPlaneHeight, TextureFormat.Rgba8Unorm, pixels);
        _views.Add((index, visibility), (nint)image);
        return image;
    }

    private TextureView* Upload(int width, int height, TextureFormat format, ReadOnlySpan<byte> pixels)
    {
        int pitch = width * (format == TextureFormat.R8Unorm ? 1 : 4);
        if (pixels.Length != pitch * height)
            throw new InvalidDataException($"Expected a {width}x{height} {format} lightmap.");
        var image = _images.Image(width, height, format, 1, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _images.Write(image, 0, width, height, pitch, pixels);
        return _images.View(image);
    }

    public void Dispose()
    {
        _images.Dispose();
        _views.Clear();
        _white = null;
        _sampler = null;
        _probeSampler = null;
        _preview = null;
    }
}
