using System.Diagnostics;

namespace IW4.Render.WebGpu.Graphics;

// The bundled wgpu-native API exposes raw counters without a timestamp period.
// Each GPU timestamp lies between encoding the last pass and reading the result.
// Bound the period using two such intervals, without waiting for the GPU.
internal sealed class GpuTimestampCalibration
{
    private ulong _firstTick;
    private long _firstEncoding;
    private long _firstRead;
    private double? _period;

    internal double? MillisecondsPerTick(ulong tick, long encoding)
    {
        if (_period.HasValue) return _period;
        long read = Stopwatch.GetTimestamp();
        if (_firstTick == 0 || tick <= _firstTick)
        {
            _firstTick = tick;
            _firstEncoding = encoding;
            _firstRead = read;
            return null;
        }

        double min = Stopwatch.GetElapsedTime(_firstRead, encoding).TotalMilliseconds;
        double max = Stopwatch.GetElapsedTime(_firstEncoding, read).TotalMilliseconds;
        // Wait until the midpoint's worst-case error is at most 2%.
        if (max - min > 0.04 * min) return null;
        _period = (min + max) / (2.0 * (tick - _firstTick));
        return _period;
    }
}
