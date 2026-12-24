using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace IW4.Studio.Desktop.Views;

// wgpu-native owns the Metal device and presentation queue. This host owns only
// the CAMetalLayer installed on Silk's Cocoa content view.
[SupportedOSPlatform("macos")]
internal sealed class CocoaMetalLayerHost : IDisposable
{
    private const ulong Bgra8Unorm = 80;
    private readonly int _ownerThreadId;
    private nint _contentView;
    private nint _previousLayer;
    private nint _layer;
    private nint _device;
    private bool _previousWantsLayer;
    private bool _viewChanged;
    private bool _layerInstalled;
    private bool _disposed;
    private int _width = -1;
    private int _height = -1;

    internal CocoaMetalLayerHost(nint cocoaWindow, int width, int height)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("A Cocoa Metal layer requires macOS.");
        if (cocoaWindow == 0)
            throw new ArgumentException("A Cocoa NSWindow is required.", nameof(cocoaWindow));
        ValidateSize(width, height);
        _ownerThreadId = Environment.CurrentManagedThreadId;
        CocoaMetalLayerNative.EnsureFrameworksLoaded();

        _contentView = CocoaMetalLayerNative.GetContentView(cocoaWindow);
        if (_contentView == 0)
            throw new InvalidOperationException("The Cocoa NSWindow does not have a content view.");
        CocoaMetalLayerNative.Retain(_contentView);
        try
        {
            _previousWantsLayer = CocoaMetalLayerNative.GetWantsLayer(_contentView);
            _previousLayer = CocoaMetalLayerNative.GetLayer(_contentView);
            CocoaMetalLayerNative.Retain(_previousLayer);

            _device = CocoaMetalLayerNative.CreateDefaultDevice();
            if (_device == 0)
                throw new PlatformNotSupportedException("Metal did not provide a system-default GPU device.");

            _layer = CocoaMetalLayerNative.CreateLayer();
            CocoaMetalLayerNative.SetDevice(_layer, _device);
            CocoaMetalLayerNative.SetPixelFormat(_layer, Bgra8Unorm);
            CocoaMetalLayerNative.SetFramebufferOnly(_layer, false);
            CocoaMetalLayerNative.SetMaximumDrawableCount(_layer, 3);
            CocoaMetalLayerNative.SetDisplaySyncEnabled(_layer, false);
            CocoaMetalLayerNative.SetAllowsNextDrawableTimeout(_layer, true);
            Resize(width, height);

            CocoaMetalLayerNative.SetWantsLayer(_contentView, true);
            _viewChanged = true;
            CocoaMetalLayerNative.SetLayer(_contentView, _layer);
            _layerInstalled = true;
        }
        catch
        {
            ReleaseResources();
            _disposed = true;
            throw;
        }
    }

    internal nint Layer
    {
        get
        {
            EnsureOwnerThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _layer;
        }
    }

    internal void Resize(int width, int height)
    {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateSize(width, height);
        if (_width == width && _height == height)
            return;
        CocoaMetalLayerNative.SetDrawableSize(_layer, width, height);
        _width = width;
        _height = height;
    }

    public void Dispose()
    {
        EnsureOwnerThread();
        if (_disposed)
            return;
        ReleaseResources();
        _disposed = true;
    }

    private void ReleaseResources()
    {
        if (_viewChanged && _contentView != 0)
        {
            nint currentLayer = CocoaMetalLayerNative.GetLayer(_contentView);
            if (!_layerInstalled || currentLayer == _layer)
            {
                CocoaMetalLayerNative.SetLayer(_contentView, _previousLayer);
                CocoaMetalLayerNative.SetWantsLayer(_contentView, _previousWantsLayer);
            }
        }
        CocoaMetalLayerNative.Release(_layer);
        CocoaMetalLayerNative.Release(_device);
        CocoaMetalLayerNative.Release(_previousLayer);
        CocoaMetalLayerNative.Release(_contentView);
        _layer = _device = _previousLayer = _contentView = 0;
        _viewChanged = _layerInstalled = false;
    }

    private static void ValidateSize(int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("The Cocoa layer host must be used on its owning render thread.");
    }
}
