using System.Diagnostics;
using Avalonia.Threading;

namespace IW4.Studio.Desktop.ViewModels;

// The timer requests frames. Elapsed time determines the playhead even when
// the UI misses a tick. Each preview supplies its own units and end rules.
internal sealed class PreviewPlaybackClock : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _elapsed = new();
    private readonly Action _tick;
    private double _startPosition;

    internal PreviewPlaybackClock(Action tick, TimeSpan? interval = null)
    {
        _tick = tick;
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = interval ?? TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;
    }

    internal static TimeSpan ThirtyFps { get; } = TimeSpan.FromSeconds(1d / 30);
    internal bool IsPlaying => _elapsed.IsRunning;

    internal void Start(double position)
    {
        _startPosition = position;
        _elapsed.Restart();
        _timer.Start();
    }

    internal void Rebase(double position)
    {
        _startPosition = position;
        if (IsPlaying)
            _elapsed.Restart();
        else
            _elapsed.Reset();
    }

    internal double Position(double unitsPerSecond = 1d) =>
        _startPosition + _elapsed.Elapsed.TotalSeconds * unitsPerSecond;

    internal void SetRunning(bool running)
    {
        if (running == IsPlaying)
            return;

        if (running)
        {
            _elapsed.Start();
            _timer.Start();
        }
        else
        {
            Stop();
        }
    }

    internal bool Pause()
    {
        if (!IsPlaying)
            return false;

        _tick();
        // A non-looping animation can finish during this last sample.
        if (!IsPlaying)
            return false;

        Stop();
        return true;
    }

    internal void Stop()
    {
        _timer.Stop();
        _elapsed.Stop();
    }

    public void Dispose()
    {
        Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e) => _tick();
}
