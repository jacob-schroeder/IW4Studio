using IW4.Studio.Desktop.Persistence;
using Silk.NET.Core.Contexts;

namespace IW4.Studio.Desktop.Rendering;

// Owned by the editor dispatcher. Concurrent previews use separate devices,
// and only one detached device is retained when their windows close.
internal sealed class LivePreviewDeviceCache : IDisposable
{
    private LivePreviewDevice? _idle;
    private bool _disposed;

    internal LivePreviewDevice Rent(INativeWindow native, nint metalLayer, string sourcePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_idle is { } cached)
        {
            _idle = null;
            try
            {
                if (cached.Generation == MapPipelineStore.Generation &&
                    cached.Gpu.TryAttachSurface(native, metalLayer))
                    return cached;
            }
            catch
            {
                cached.Dispose();
                throw;
            }
            cached.Dispose();
        }
        return new LivePreviewDevice(native, metalLayer, sourcePath);
    }

    internal void Return(LivePreviewDevice device)
    {
        device.Gpu.DetachSurface();
        if (_disposed || device.Generation != MapPipelineStore.Generation || _idle is not null)
            device.Dispose();
        else
            _idle = device;
    }

    internal Task ClearAsync()
    {
        var idle = _idle;
        _idle = null;
        return Task.Run(() =>
        {
            using (idle)
                MapPipelineStore.Clear();
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _idle?.Dispose();
        _idle = null;
    }
}
