using System.Numerics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IW4.Formats.XModel;
using IW4.Formats.SourceFormat.Material;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Rendering;

namespace IW4.Radiant.Desktop.Views;

// The shared WebGPU preview session supplies browser thumbnails and the
// orbitable enlarged preview. Decoded materials are retained across a batch.
internal sealed class XModelPreviewRenderer
{
    private readonly Func<string, MaterialSource?>? _resolveMaterial;
    private readonly Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)>? _resolveNativeTexture;
    private readonly Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> _iw4Texture;
    private readonly Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> _cod4Texture;
    private readonly Dictionary<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> _textures = new(StringComparer.Ordinal);

    private XModelPreviewRenderer()
    {
        _iw4Texture = name => Texture(name, false);
        _cod4Texture = name => Texture(name, true);
    }

    internal XModelPreviewRenderer(Func<string, MaterialSource?> resolveMaterial) : this() =>
        _resolveMaterial = resolveMaterial;

    internal XModelPreviewRenderer(Func<string, (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface)> resolveNativeTexture) : this() =>
        _resolveNativeTexture = resolveNativeTexture;

    internal unsafe Bitmap Render(XModelSource source, int size, float yaw = -45, float pitch = 25, float zoom = 1,
        Vector2 pan = default, XModelSource? framingSource = null)
    {
        byte[] pixels = SceneModelPreview.Render(source, size, yaw, pitch, zoom, pan, framingSource,
            source.IsCoD4Raw ? _cod4Texture : _iw4Texture);
        fixed (byte* data = pixels)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (nint)data, new PixelSize(size, size),
                new Avalonia.Vector(96, 96), checked(size * 4));
    }

    private (int Width, int Height, byte[] Pixels, MaterialSurfaceState Surface) Texture(string name, bool coD4Raw)
    {
        if (_textures.TryGetValue(name, out var texture)) return texture;
        if (_resolveNativeTexture is not null)
        {
            texture = _resolveNativeTexture(name);
            _textures.Add(name, texture);
            return texture;
        }
        try
        {
            if (_resolveMaterial?.Invoke(name) is not { IsSky: false } material)
                throw new FileNotFoundException($"Model material '{name}' has no available color image. Extract its material and image into the raw asset folder.");
            var (size, pixels) = SceneMaterialTextures.Decode(material, 256);
            texture = (size.Width, size.Height, pixels, material.Surface);
        }
        catch (Exception exception) when (coD4Raw && FileOperationErrors.IsExpected(exception))
        {
            // Missing CoD4 images should not hide otherwise usable model geometry.
            return (1, 1, [200, 200, 200, 255], MaterialSurfaceState.Opaque);
        }
        _textures.Add(name, texture);
        return texture;
    }
}
