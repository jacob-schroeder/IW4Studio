using System.Diagnostics;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace IW4.Render.WebGpu.Graphics;

// Resolve the previous frame before reusing its query slots. Metal may not
// publish an end-of-pass counter early enough to resolve it in the same frame.
internal sealed unsafe class GpuFrameTimer
{
    private const ulong ResultBytes = 2 * sizeof(ulong);
    private readonly GpuDevice _gpu;
    private readonly PfnBufferMapCallback _mapCallback;
    private readonly QuerySet* _queries;
    private readonly Buffer* _resolved;
    private readonly Buffer* _readback;
    private readonly GpuTimestampCalibration? _calibration;
    private long _queryStart;
    private long _readbackStart;
    private bool _firstPass;
    private bool _pending;
    private volatile bool _mapComplete;
    private BufferMapAsyncStatus _mapStatus;

    internal GpuFrameTimer(GpuDevice gpu, GpuResources resources)
    {
        _gpu = gpu;
        if (!gpu.NanosecondTimestamps)
            _calibration = new GpuTimestampCalibration();

        var queries = new QuerySetDescriptor { Type = QueryType.Timestamp, Count = 2 };
        _queries = gpu.Api.DeviceCreateQuerySet(gpu.Device, &queries);
        if (_queries == null)
            throw new InvalidOperationException("WebGPU could not allocate GPU timestamp queries.");
        resources.Own(() => gpu.Api.QuerySetRelease(_queries));
        gpu.Check();
        _resolved = resources.Buffer(ResultBytes, BufferUsage.QueryResolve | BufferUsage.CopySrc);
        _readback = resources.Buffer(ResultBytes, BufferUsage.MapRead);
        _mapCallback = new(OnMapped);
        resources.Own(ReleaseCallback);
    }

    internal void Begin(CommandEncoder* encoder)
    {
        if (_pending) return;
        _readbackStart = _queryStart;
        if (_readbackStart != 0)
        {
            _gpu.Api.CommandEncoderResolveQuerySet(encoder, _queries, 0, 2, _resolved, 0);
            _gpu.Api.CommandEncoderCopyBufferToBuffer(encoder, _resolved, 0, _readback, 0, ResultBytes);
        }
        _firstPass = true;
    }

    internal bool TryGetWrites(bool lastPass, out RenderPassTimestampWrites writes)
    {
        writes = default;
        if (_pending || (!_firstPass && !lastPass))
            return false;

        writes = new RenderPassTimestampWrites
        {
            QuerySet = _queries,
            BeginningOfPassWriteIndex = _firstPass ? 0u : WebGPU.QuerySetIndexUndefined,
            EndOfPassWriteIndex = lastPass ? 1u : WebGPU.QuerySetIndexUndefined
        };
        if (lastPass) _queryStart = Stopwatch.GetTimestamp();
        _firstPass = false;
        return true;
    }

    internal void AfterSubmit()
    {
        if (_pending || _readbackStart == 0) return;
        _mapComplete = false;
        _pending = true;
        _gpu.Api.BufferMapAsync(_readback, MapMode.Read, 0, (nuint)ResultBytes, _mapCallback, null);
    }

    internal double? ReadMilliseconds(bool measuring)
    {
        if (!measuring) _queryStart = 0;
        if (!_pending || !_mapComplete) return null;
        _pending = false;
        if (_mapStatus != BufferMapAsyncStatus.Success) return null;

        try
        {
            if (!measuring) return null;
            ulong* ticks = (ulong*)_gpu.Api.BufferGetConstMappedRange(_readback, 0, (nuint)ResultBytes);
            if (ticks == null || ticks[0] == 0 || ticks[1] <= ticks[0]) return null;
            double duration = ticks[1] - ticks[0];
            return _calibration is null
                ? duration / 1_000_000
                : duration * _calibration.MillisecondsPerTick(ticks[0], _readbackStart);
        }
        finally
        {
            _gpu.Api.BufferUnmap(_readback);
        }
    }

    private void OnMapped(BufferMapAsyncStatus status, void* data)
    {
        _mapStatus = status;
        _mapComplete = true;
    }

    private void ReleaseCallback()
    {
        if (_pending)
        {
            if (!_mapComplete) _gpu.Drain();
            if (_mapStatus == BufferMapAsyncStatus.Success)
                _gpu.Api.BufferUnmap(_readback);
        }
        _mapCallback.Dispose();
    }
}
