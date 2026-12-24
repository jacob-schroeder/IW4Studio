using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using IW4.Desktop.Rendering;
using IW4.Render.WebGpu.Graphics;

namespace IW4.Studio.Desktop.Editors;

// Owns a WebGPU preview session for an Avalonia image. The timer runs only
// while one requested frame has a pending asynchronous readback.
internal sealed class GpuPreviewPresenter<TRenderer> where TRenderer : class, IDisposable
{
    private readonly Avalonia.Controls.Image _image;
    private readonly Func<GpuDevice, TRenderer> _initialize;
    private readonly GpuPreviewDraw _draw;
    private readonly Action<Exception> _failure;
    private readonly Func<bool> _shouldRender;
    private readonly PreviewVisibility _visibility;
    private readonly DispatcherTimer _completionTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(16)
    };
    private GpuDevice? _gpu;
    private GpuPreviewTarget? _target;
    private TRenderer? _renderer;
    private WriteableBitmap? _bitmap;
    private bool _dirty;
    private bool _reset;
    private bool _rendering;
    private PixelSize _renderSize;

    internal GpuPreviewPresenter(
        Avalonia.Controls.Image image,
        Func<GpuDevice, TRenderer> initialize,
        GpuPreviewDraw draw,
        Action<Exception> failure,
        Func<bool>? shouldRender = null)
    {
        _image = image;
        _initialize = initialize;
        _draw = draw;
        _failure = failure;
        _shouldRender = shouldRender ?? (() => true);
        _visibility = new PreviewVisibility(image, OnVisibilityChanged);
        _image.DetachedFromVisualTree += OnDetached;
        _completionTimer.Tick += OnCompletionTick;
    }

    internal void RequestRender()
    {
        _dirty = true;
        if (!_rendering && _target is not { Pending: true })
            RenderRequestedFrame();
    }

    internal TRenderer Renderer => _renderer ?? throw new InvalidOperationException("The WebGPU preview is inactive.");
    internal bool IsVisible => _visibility.IsVisible;
    internal event Action? VisibilityChanged;

    private void OnVisibilityChanged()
    {
        VisibilityChanged?.Invoke();
        if (IsVisible)
            RequestRender();
    }

    internal void Clear()
    {
        _dirty = false;
        ClearBitmap();
        _reset = true;
        if (!_rendering && _target is not { Pending: true })
        {
            _completionTimer.Stop();
            ReleaseSession();
        }
    }

    private void RenderRequestedFrame()
    {
        if (_rendering || !_dirty || !_visibility.IsVisible || !_shouldRender() ||
            TopLevel.GetTopLevel(_image) is not { } host)
            return;
        if (_image.Bounds.Width <= 0 || _image.Bounds.Height <= 0)
            return;
        _dirty = false;
        _rendering = true;
        try
        {
            if (_gpu is null)
            {
                _gpu = new GpuDevice();
                _renderer = _initialize(_gpu);
                _target = new GpuPreviewTarget(_gpu);
            }
            _renderSize = GpuPreviewBitmap.SizeFor(_image.Bounds.Size, host.RenderScaling);
            GpuPreviewTarget target = _target ?? throw new InvalidOperationException("WebGPU preview target is unavailable.");
            target.Render(_renderSize.Width, _renderSize.Height, _draw);
            _completionTimer.Start();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            HandleFailure(error);
        }
        finally
        {
            _rendering = false;
            if (_reset && _target is not { Pending: true })
                ReleaseSession();
        }
    }

    private void OnCompletionTick(object? sender, EventArgs e)
    {
        try
        {
            if (_target is null || !_target.TryRead(_reset ? null : CopyMappedRows))
                return;
            _completionTimer.Stop();
            if (_reset)
                ReleaseSession();
            RenderRequestedFrame();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            HandleFailure(error);
        }
    }

    private void HandleFailure(Exception error)
    {
        _completionTimer.Stop();
        ReleaseSession();
        _failure(error);
    }

    private void CopyMappedRows(nint pixels, int sourceStride)
    {
        _bitmap = GpuPreviewBitmap.Copy(_bitmap, _renderSize, pixels, sourceStride);
        if (!ReferenceEquals(_image.Source, _bitmap))
            _image.Source = _bitmap;
        _image.InvalidateVisual();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Clear();

    private void ReleaseSession()
    {
        _target?.Dispose();
        _target = null;
        _renderer?.Dispose();
        _renderer = null;
        _gpu?.Dispose();
        _gpu = null;
        ClearBitmap();
        _reset = false;
    }

    private void ClearBitmap()
    {
        _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
