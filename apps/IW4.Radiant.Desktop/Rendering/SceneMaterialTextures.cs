using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IW4.Game.Assets.Material;
using IW4.Radiant.Desktop.Materials;
using RsxSamplerDecoder = IW4.Render.Textures.RsxSamplerDecoder;
using IW4.Render.WebGpu.Graphics;
using Silk.NET.WebGPU;
using PixelFormat = Avalonia.Platform.PixelFormat;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed unsafe class SceneMaterialTextures(GpuDevice gpu) : IDisposable
{
    private readonly GpuResources _resources = new(gpu);
    private readonly Dictionary<string, nint> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, nint> _cubes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialSource> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<MaterialSamplerState, nint> _samplers = [];
    private TextureView* _flatNormal;
    private TextureView* _empty;
    // Cap the decoded images waiting for the render thread (4 MiB each at 1024²).
    private const int DecodeLimit = 4;
    private readonly Dictionary<string, (int Revision, Task<(PixelSize Size, byte[] Pixels)> Task)> _decoding =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _uploaded = new(StringComparer.Ordinal);
    private int _revision;
    private TextureView* _fallback;
    private TextureView* _fallbackCube;
    internal Sampler* Sampler { get; private set; }
    internal bool HasPendingTextures => _pending.Count != 0 || _decoding.Count != 0;
    internal string? Error { get; private set; }

    internal TextureView* Get(string name, Func<string, MaterialSource?>? resolve)
    {
        if (_textures.TryGetValue(name, out nint texture)) return (TextureView*)texture;
        if (_pending.ContainsKey(name)) return Fallback();
        MaterialSource? source;
        try { source = resolve?.Invoke(name); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Fail(name, exception.Message);
            return (TextureView*)(_textures[name] = (nint)Fallback());
        }
        if (source is null || source.IsSky)
        {
            Fail(name, "No preview image is available.");
            return (TextureView*)(_textures[name] = (nint)Fallback());
        }
        _pending.Add(name, source.WaterFallback is { HasPreviewImage: true } fallback ? fallback : source);
        return Fallback();
    }

    internal Sampler* SamplerFor(MaterialSource? source)
    {
        if (source is null) return Sampler;
        if (!_samplers.TryGetValue(source.SamplerState, out nint sampler))
        {
            sampler = (nint)GpuTextures.CreateSampler(_resources, RsxSamplerDecoder.Decode(source.SamplerState));
            _samplers.Add(source.SamplerState, sampler);
        }
        return (Sampler*)sampler;
    }

    internal TextureView* Layer(MaterialSource? layer, bool normal = false)
    {
        if (layer is not null)
        {
            if (!_textures.TryGetValue(layer.Name, out nint image))
                _pending.TryAdd(layer.Name, layer);
            else if ((TextureView*)image != _fallback)
                return (TextureView*)image;
        }
        // Missing auxiliary maps must contribute no perturbation, reflection or foam.
        if (normal)
        {
            if (_flatNormal == null) _flatNormal = Upload(1, 1, [128, 128, 255, 128]);
            return _flatNormal;
        }
        if (_empty == null) _empty = Upload(1, 1, [0, 0, 0, 0]);
        return _empty;
    }

    internal bool IsReady(string name) => _textures.ContainsKey(name);
    internal TextureView* Neutral() => Fallback();

    internal TextureView* Cube(string name, MaterialSource? source)
    {
        if (_cubes.TryGetValue(name, out nint cached)) return (TextureView*)cached;
        if (source is null || !source.IsSky) return FallbackCube();
        try
        {
            var image = MaterialImages.LoadCube(source, 2048);
            int faceBytes = checked(image.Width * image.Height * 4);
            Texture* cube = _resources.Image(image.Width, image.Height, TextureFormat.Rgba8Unorm, 1,
                TextureUsage.TextureBinding | TextureUsage.CopyDst, depth: 6);
            ReadOnlySpan<byte> pixels = image.RgbaBytes.Span;
            for (int face = 0; face < 6; face++)
                _resources.Write(cube, 0, image.Width, image.Height, image.Width * 4,
                    pixels.Slice(face * faceBytes, faceBytes), layer: face);
            TextureView* view = _resources.View(cube, dimension: TextureViewDimension.DimensionCube);
            _cubes[name] = (nint)view;
            return view;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or
                                           FormatException or NotSupportedException or ArgumentException)
        {
            Fail(name, exception.Message);
            return FallbackCube();
        }
    }

    internal void UploadCube(string name, int edge, IReadOnlyList<byte[]> mips)
    {
        if (_cubes.ContainsKey(name)) return;
        Texture* cube = _resources.Image(edge, edge, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, levels: (uint)mips.Count, depth: 6);
        for (int level = 0; level < mips.Count; level++)
        {
            int size = Math.Max(1, edge >> level);
            int faceBytes = checked(size * size * 4);
            if (mips[level].Length != faceBytes * 6)
                throw new InvalidDataException($"Reflection probe '{name}' has an invalid mip {level}.");
            _resources.Write(cube, level, size, size, size * 4, mips[level], depth: 6);
        }
        _cubes[name] = (nint)_resources.View(cube, (uint)mips.Count, TextureViewDimension.DimensionCube);
    }

    internal void UploadRaw(string name, int width, int height, byte[] pixels)
    {
        if (_textures.ContainsKey(name)) return;
        _textures[name] = (nint)Upload(width, height, pixels);
    }

    private TextureView* Upload(int width, int height, ReadOnlySpan<byte> pixels)
    {
        Texture* image = _resources.Image(width, height, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _resources.Write(image, 0, width, height, width * 4, pixels);
        return _resources.View(image);
    }

    internal IReadOnlySet<string> UploadReady()
    {
        _uploaded.Clear();
        foreach (var (name, decode) in _decoding)
        {
            if (!decode.Task.IsCompleted) continue;
            _decoding.Remove(name);
            if (decode.Revision != _revision)
            {
                _ = decode.Task.Exception;
                continue;
            }
            _pending.Remove(name);
            try
            {
                var (size, pixels) = decode.Task.GetAwaiter().GetResult();
                _textures[name] = (nint)Upload(size.Width, size.Height, pixels);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or
                                               FormatException or NotSupportedException or ArgumentException)
            {
                Fail(name, exception.Message);
                _textures[name] = (nint)Fallback();
            }
            _uploaded.Add(name);
        }
        foreach (var (name, source) in _pending)
        {
            if (_decoding.Count >= DecodeLimit) break;
            if (!_decoding.ContainsKey(name))
                _decoding.Add(name, (_revision, Task.Run(() => Decode(source))));
        }
        return _uploaded;
    }

    internal void Reload()
    {
        _revision++;
        _pending.Clear();
        _textures.Clear();
        _cubes.Clear();
        _samplers.Clear();
        _flatNormal = null;
        _empty = null;
        Error = null;
        _fallback = null;
        _fallbackCube = null;
        Sampler = null;
        _resources.Dispose();
    }

    private TextureView* Fallback()
    {
        if (_fallback != null) return _fallback;
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int at = (y * size + x) * 4;
            byte shade = ((x / 8 + y / 8) & 1) == 0 ? (byte)112 : (byte)88;
            pixels[at] = pixels[at + 1] = pixels[at + 2] = shade;
            pixels[at + 3] = 255;
        }
        _fallback = Upload(size, size, pixels);
        Sampler = _resources.LinearSampler();
        return _fallback;
    }

    private TextureView* FallbackCube()
    {
        if (_fallbackCube != null) return _fallbackCube;
        Texture* cube = _resources.Image(1, 1, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, depth: 6);
        byte[] black = [0, 0, 0, 255];
        for (int face = 0; face < 6; face++)
            _resources.Write(cube, 0, 1, 1, 4, black, layer: face);
        _fallbackCube = _resources.View(cube, dimension: TextureViewDimension.DimensionCube);
        if (Sampler == null) Sampler = _resources.LinearSampler();
        return _fallbackCube;
    }

    private void Fail(string name, string reason)
    {
        Error ??= $"Material '{name.Replace('\0', '/')}' - {reason}";
    }

    internal static (PixelSize Size, byte[] Pixels) Decode(MaterialSource source, int maximumSize = 1024)
    {
        using var decoded = MaterialImages.Load(source, maximumSize);
        PixelSize size = decoded.PixelSize;
        using var converted = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var buffer = converted.Lock();
        decoded.CopyPixels(buffer);
        int rowBytes = checked(size.Width * 4);
        var pixels = new byte[checked(rowBytes * size.Height)];
        for (int row = 0; row < size.Height; row++)
            Marshal.Copy(buffer.Address + row * buffer.RowBytes, pixels, row * rowBytes, rowBytes);
        return (size, pixels);
    }

    public void Dispose() => Reload();
}
