using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using IW4.Game.Assets.Material;
using IW4.Radiant.Desktop.Materials;
using Silk.NET.OpenGL;
using PixelFormat = Avalonia.Platform.PixelFormat;

namespace IW4.Radiant.Desktop.Rendering;

internal sealed class SceneMaterialTextures
{
    private const int FallbackSize = 128;
    private static readonly string[][] DefaultGlyphs =
    [
        ["11110", "10001", "10001", "10001", "10001", "10001", "11110"], // D
        ["11111", "10000", "10000", "11110", "10000", "10000", "11111"], // E
        ["11111", "10000", "10000", "11110", "10000", "10000", "10000"], // F
        ["01110", "10001", "10001", "11111", "10001", "10001", "10001"], // A
        ["10001", "10001", "10001", "10001", "10001", "10001", "01110"], // U
        ["10000", "10000", "10000", "10000", "10000", "10000", "11111"], // L
        ["11111", "00100", "00100", "00100", "00100", "00100", "00100"]  // T
    ];

    private readonly Dictionary<string, uint> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialSource> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _failures = new(StringComparer.Ordinal);
    private Task<(PixelSize Size, byte[] Pixels)>? _decode;
    private string _decodingMaterial = "";
    private MaterialSource? _decodingSource;
    private int _revision, _decodeRevision;
    private uint _fallbackTexture;

    internal string? Error { get; private set; }
    internal bool HasPendingTextures => _pending.Count != 0 || _decode is not null;
    internal bool IsReady(string material) => _textures.ContainsKey(material);
    internal IEnumerable<string> Unavailable(IEnumerable<string> materials) => materials.Where(material =>
        _textures.TryGetValue(material, out uint texture) && (texture == 0 || texture == _fallbackTexture));

    internal void Reload(GL gl)
    {
        Clear(gl);
        Error = null;
    }

    internal void RemoveUnused(GL gl, IEnumerable<string> materials)
    {
        var used = materials.ToHashSet(StringComparer.Ordinal);
        RemoveWhere(gl, name => !used.Contains(name));
    }

    internal void RemoveWhere(GL gl, Func<string, bool> remove)
    {
        bool ShouldRemove(string key)
        {
            int channel = key.IndexOf('\0');
            return remove(channel < 0 ? key : key[..channel]);
        }
        foreach (string material in _textures.Keys.Where(ShouldRemove).ToArray())
        {
            uint texture = _textures[material];
            if (texture != 0 && texture != _fallbackTexture)
                gl.DeleteTexture(texture);
            _textures.Remove(material);
            if (_failures.Remove(material, out string? failure) && failure == Error)
                Error = _failures.Values.FirstOrDefault();
        }
        foreach (string material in _pending.Keys.Where(ShouldRemove).ToArray())
            _pending.Remove(material);
    }

    internal void DropPendingMaterialMaps()
    {
        // Auxiliary maps use a material name followed by a NUL and the channel name.
        foreach (string key in _pending.Keys.Where(key => key.Contains('\0')).ToArray())
            _pending.Remove(key);
    }

    internal void ForgetHandles()
    {
        CancelPending();
        _textures.Clear();
        _failures.Clear();
        _fallbackTexture = 0;
    }

    internal uint GetFxTexture(GL gl, string material, Func<string, MaterialSource?>? resolveMaterial,
        out string? notice)
    {
        uint texture = GetTexture(gl, material, resolveMaterial);
        notice = _failures.GetValueOrDefault(material);
        if (texture != 0 && texture != _fallbackTexture) return texture;
        notice ??= IsReady(material) ? $"FX texture '{material}' is unavailable."
            : $"Preparing FX texture '{material}'…";
        return 0;
    }

    internal uint GetTexture(GL gl, string material, Func<string, MaterialSource?>? resolveMaterial)
    {
        if (_textures.TryGetValue(material, out uint texture))
            return texture;
        if (_pending.ContainsKey(material)) return GetFallbackTexture(gl);
        texture = 0;
        try
        {
            MaterialSource? source = resolveMaterial?.Invoke(material);
            if (source is { IsSky: true })
            {
                // Sky materials require their cubemap path; never represent them as a 2D surface.
            }
            else if (source is null)
            {
                _failures[material] = $"Material '{material}' is unavailable.";
                Error ??= _failures[material];
                texture = GetFallbackTexture(gl);
            }
            else
            {
                _pending.Add(material, source.WaterFallback is { HasPreviewImage: true } fallback ? fallback : source);
                return GetFallbackTexture(gl);
            }
        }
        catch (Exception exception) when (SceneRenderer.IsRenderException(exception) ||
            exception is InvalidDataException or UnauthorizedAccessException)
        {
            if (texture != 0)
                gl.DeleteTexture(texture);
            _failures[material] = $"Texture '{material}': {exception.Message}";
            Error ??= _failures[material];
            texture = GetFallbackTexture(gl);
        }
        _textures.Add(material, texture);
        return texture;
    }

    internal uint GetMapTexture(GL gl, MaterialSource? image)
    {
        if (image is null) return 0;
        uint texture = GetTexture(gl, image.Name, _ => image);
        return texture == _fallbackTexture ? 0 : texture;
    }

    internal unsafe string? UploadReady(GL gl)
    {
        // Decode and upload one image at a time so ready RGBA buffers cannot accumulate.
        // Keep an invalidated active decode until it finishes before starting another.
        if (_decode is null && _pending.Count != 0)
        {
            var next = _pending.First();
            _decodingMaterial = next.Key;
            _decodingSource = next.Value;
            _decodeRevision = _revision;
            _decode = Task.Run(() => Decode(next.Value));
        }
        if (_decode is not { IsCompleted: true } ready) return null;
        string material = _decodingMaterial;
        _decode = null;
        _decodingMaterial = "";
        _pending.TryGetValue(material, out MaterialSource? source);
        bool current = _decodeRevision == _revision &&
            source is not null && ReferenceEquals(source, _decodingSource);
        _decodingSource = null;
        if (!current || source is null)
        {
            _ = ready.Exception;
            return null;
        }
        _pending.Remove(material);
        uint texture = 0;
        try
        {
            var (size, pixels) = ready.GetAwaiter().GetResult();
            texture = gl.GenTexture();
            gl.BindTexture(TextureTarget.Texture2D, texture);
            gl.BindBuffer(BufferTargetARB.PixelUnpackBuffer, 0);
            gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
            gl.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
            fixed (byte* address = pixels)
                gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)size.Width, (uint)size.Height,
                    0, Silk.NET.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, address);
            if (source.Name.Contains('\0'))
            {
                MaterialSamplerState state = source.SamplerState;
                bool nearest = (state & MaterialSamplerState.FilterMask) is
                    MaterialSamplerState.FilterNearest or MaterialSamplerState.FilterDisabled;
                MaterialSamplerState mip = state & MaterialSamplerState.MipMapMask;
                TextureMinFilter minFilter = mip switch
                {
                    MaterialSamplerState.MipMapNearest => nearest ? TextureMinFilter.NearestMipmapNearest : TextureMinFilter.LinearMipmapNearest,
                    MaterialSamplerState.MipMapLinear => nearest ? TextureMinFilter.NearestMipmapLinear : TextureMinFilter.LinearMipmapLinear,
                    _ => nearest ? TextureMinFilter.Nearest : TextureMinFilter.Linear
                };
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)minFilter);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter,
                    (int)(nearest ? TextureMagFilter.Nearest : TextureMagFilter.Linear));
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS,
                    (int)((state & MaterialSamplerState.ClampU) != 0 ? TextureWrapMode.ClampToEdge : TextureWrapMode.Repeat));
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT,
                    (int)((state & MaterialSamplerState.ClampV) != 0 ? TextureWrapMode.ClampToEdge : TextureWrapMode.Repeat));
                if (mip != MaterialSamplerState.MipMapDisabled) gl.GenerateMipmap(TextureTarget.Texture2D);
            }
            else
            {
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
                gl.GenerateMipmap(TextureTarget.Texture2D);
            }
        }
        catch (Exception exception) when (SceneRenderer.IsRenderException(exception) ||
            exception is InvalidDataException or UnauthorizedAccessException)
        {
            if (texture != 0) gl.DeleteTexture(texture);
            _failures[material] = $"Texture '{material}': {exception.Message}";
            Error ??= _failures[material];
            texture = GetFallbackTexture(gl);
        }
        _textures.Add(material, texture);
        return material;
    }

    private static (PixelSize Size, byte[] Pixels) Decode(MaterialSource source)
    {
        using var decoded = MaterialImages.Load(source, 1024);
        PixelSize size = decoded.PixelSize;
        using var converted = new WriteableBitmap(size, new Avalonia.Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var buffer = converted.Lock();
        decoded.CopyPixels(buffer);
        int rowBytes = checked(size.Width * 4);
        var pixels = new byte[checked(rowBytes * size.Height)];
        for (int row = 0; row < size.Height; row++)
            Marshal.Copy(buffer.Address + row * buffer.RowBytes, pixels, row * rowBytes, rowBytes);
        return (size, pixels);
    }

    private void CancelPending()
    {
        _revision++;
        _pending.Clear();
    }

    internal void Clear(GL gl)
    {
        CancelPending();
        foreach (uint texture in _textures.Values)
            if (texture != 0 && texture != _fallbackTexture)
                gl.DeleteTexture(texture);
        _textures.Clear();
        _failures.Clear();
        if (_fallbackTexture != 0)
            gl.DeleteTexture(_fallbackTexture);
        _fallbackTexture = 0;
    }

    private unsafe uint GetFallbackTexture(GL gl)
    {
        if (_fallbackTexture != 0) return _fallbackTexture;

        uint texture = 0;
        try
        {
            byte[] pixels = CreateFallbackPixels();
            texture = gl.GenTexture();
            gl.BindTexture(TextureTarget.Texture2D, texture);
            gl.BindBuffer(BufferTargetARB.PixelUnpackBuffer, 0);
            gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
            gl.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
            fixed (byte* address = pixels)
                gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, FallbackSize, FallbackSize, 0,
                    Silk.NET.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, address);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
            _fallbackTexture = texture;
            return texture;
        }
        catch (Exception exception) when (SceneRenderer.IsRenderException(exception) || exception is UnauthorizedAccessException)
        {
            if (texture != 0) gl.DeleteTexture(texture);
            Error ??= $"DEFAULT fallback is unavailable: {exception.Message}";
            return 0;
        }
    }

    private static byte[] CreateFallbackPixels()
    {
        var pixels = new byte[FallbackSize * FallbackSize * 4];
        for (int y = 0; y < FallbackSize; y++)
        for (int x = 0; x < FallbackSize; x++)
        {
            byte shade = ((x / 16 + y / 16) & 1) == 0 ? (byte)112 : (byte)88;
            SetPixel(pixels, x, y, shade, shade, shade);
        }
        DrawDefault(pixels, 23, 24);
        DrawDefault(pixels, 23, 88);
        return pixels;
    }

    private static void DrawDefault(byte[] pixels, int left, int top)
    {
        const int scale = 2;
        for (int glyphIndex = 0; glyphIndex < DefaultGlyphs.Length; glyphIndex++)
        for (int row = 0; row < DefaultGlyphs[glyphIndex].Length; row++)
        for (int column = 0; column < DefaultGlyphs[glyphIndex][row].Length; column++)
        {
            if (DefaultGlyphs[glyphIndex][row][column] != '1') continue;
            for (int y = 0; y < scale; y++)
            for (int x = 0; x < scale; x++)
                SetPixel(pixels, left + (glyphIndex * 6 + column) * scale + x, top + row * scale + y, 245, 245, 245);
        }
    }

    private static void SetPixel(byte[] pixels, int x, int y, byte red, byte green, byte blue)
    {
        int offset = (y * FallbackSize + x) * 4;
        pixels[offset] = red;
        pixels[offset + 1] = green;
        pixels[offset + 2] = blue;
        pixels[offset + 3] = byte.MaxValue;
    }
}
