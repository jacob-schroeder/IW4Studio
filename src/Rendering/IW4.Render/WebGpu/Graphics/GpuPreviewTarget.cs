using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Graphics;

// One requested frame at a time. The mapped rows retain WebGPU's required
// 256-byte pitch until the caller copies them into its presentation surface.
internal sealed unsafe class GpuPreviewTarget : IDisposable
{
    internal const int MaximumDimension = 4096;
    private readonly GpuResources _images;
    private readonly GpuDevice _gpu;
    private readonly PfnBufferMapCallback _mapCallback;
    private Texture* _color;
    private TextureView* _colorView;
    private Buffer* _readback;
    private int _width;
    private int _height;
    private int _rowPitch;
    private int _mapComplete;
    private BufferMapAsyncStatus _mapStatus;
    private bool _pending;
    private bool _disposed;

    internal GpuPreviewTarget(GpuDevice gpu)
    {
        _gpu = gpu;
        _images = new GpuResources(gpu);
        _mapCallback = new(OnMapped);
    }

    internal bool Pending => _pending;

    internal void Render(int width, int height, GpuPreviewDraw draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending)
            throw new InvalidOperationException("A preview readback is already pending.");
        if (width is < 1 or > MaximumDimension || height is < 1 or > MaximumDimension)
            throw new ArgumentOutOfRangeException(nameof(width), "Preview dimensions must be between 1 and 4096 pixels.");
        ArgumentNullException.ThrowIfNull(draw);

        EnsureSize(width, height);
        var descriptor = new CommandEncoderDescriptor();
        CommandEncoder* encoder = _gpu.Api.DeviceCreateCommandEncoder(_gpu.Device, &descriptor);
        if (encoder == null)
            throw new InvalidOperationException("WebGPU could not allocate a preview command encoder.");
        try
        {
            draw(encoder, _colorView, width, height);
            var source = new ImageCopyTexture { Texture = _color };
            var layout = new TextureDataLayout
            {
                BytesPerRow = (uint)_rowPitch,
                RowsPerImage = (uint)height
            };
            var destination = new ImageCopyBuffer { Buffer = _readback, Layout = layout };
            var extent = new Extent3D((uint)width, (uint)height, 1);
            _gpu.Api.CommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &extent);
            _gpu.Submit(encoder);
        }
        finally
        {
            _gpu.Api.CommandEncoderRelease(encoder);
        }

        Volatile.Write(ref _mapComplete, 0);
        _gpu.Api.BufferMapAsync(_readback, MapMode.Read, 0,
            checked((nuint)((long)_rowPitch * height)), _mapCallback, null);
        _pending = true;
    }

    internal bool TryRead(Action<nint, int>? copyRows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pending)
            return false;
        if (Volatile.Read(ref _mapComplete) == 0)
            _gpu.Poll();
        if (Volatile.Read(ref _mapComplete) == 0)
            return false;

        _pending = false;
        if (_mapStatus != BufferMapAsyncStatus.Success)
            throw new InvalidOperationException($"WebGPU preview readback failed: {_mapStatus}.");
        void* pixels = _gpu.Api.BufferGetConstMappedRange(_readback, 0,
            checked((nuint)((long)_rowPitch * _height)));
        if (pixels == null)
        {
            _gpu.Api.BufferUnmap(_readback);
            throw new InvalidOperationException("WebGPU preview readback returned no pixels.");
        }
        try
        {
            copyRows?.Invoke((nint)pixels, _rowPitch);
        }
        finally
        {
            _gpu.Api.BufferUnmap(_readback);
        }
        return true;
    }

    private void EnsureSize(int width, int height)
    {
        if (width == _width && height == _height)
            return;
        _images.Dispose();
        _rowPitch = checked((width * 4 + 255) & ~255);
        _color = _images.Image(width, height, TextureFormat.Rgba8Unorm, 1,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc);
        _colorView = _images.View(_color);
        _readback = _images.Buffer((ulong)_rowPitch * (uint)height, BufferUsage.MapRead);
        _width = width;
        _height = height;
    }

    private void OnMapped(BufferMapAsyncStatus status, void* data)
    {
        _mapStatus = status;
        Volatile.Write(ref _mapComplete, 1);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (_pending)
        {
            if (Volatile.Read(ref _mapComplete) == 0)
                _gpu.Drain();
            if (_mapStatus == BufferMapAsyncStatus.Success)
                _gpu.Api.BufferUnmap(_readback);
            _pending = false;
        }
        _images.Dispose();
        _mapCallback.Dispose();
        _disposed = true;
    }
}
