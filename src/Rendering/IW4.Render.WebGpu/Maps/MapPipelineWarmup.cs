using System.Diagnostics;
using System.Numerics;
using System.Threading.Channels;
using IW4.Render.SceneBuilding;
using IW4.Render.Techniques;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Shaders;

namespace IW4.Render.WebGpu.Maps;

// wgpu-hal 87576b7 locks its Metal device for library and pipeline compilation.
// Independent WebGPU devices can prime the driver's cache concurrently. Only
// the preview's own device creates the handles used for drawing.
internal sealed class MapPipelineWarmup
{
    // Workers also wait on Metal and the preview device. Allow modest oversubscription
    // but bound the number of temporary devices across all open previews.
    private static readonly SemaphoreSlim Slots = new(Math.Min(Environment.ProcessorCount * 4 / 3, 24));
    private readonly Channel<MapShaderCandidate> _candidates = Channel.CreateUnbounded<MapShaderCandidate>();
    private readonly HashSet<MapPipelineSource> _scheduled = [];
    private readonly Lock _planner = new();
    private readonly Lock _preview = new();
    private MapShaderEnvironment? _environment;
    private MapRsxConstants? _constants;

    internal void Publish(MapShaderCandidate candidate) => _candidates.Writer.TryWrite(candidate);
    internal void Complete() => _candidates.Writer.TryComplete();

    internal async Task RunAsync(GpuDevice gpu, MapPipelineCache cache, MapPipelineArchive? archive,
        Task sceneBuild, CancellationToken token)
    {
        if (archive is not null)
        {
            Complete();
            await WarmArchiveAsync(gpu, cache, archive, sceneBuild, token).ConfigureAwait(false);
            return;
        }

        if (!gpu.IsAppleSiliconMetal || !await _candidates.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            return;

        await RunWorkersAsync(gpu, async worker =>
        {
            await foreach (var candidate in _candidates.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                MapPipelineSource? color, depth;
                lock (_planner)
                {
                    color = Plan(cache.Programs, candidate, out depth);
                    if (color.HasValue && !_scheduled.Add(color.Value)) color = null;
                    if (depth.HasValue && !_scheduled.Add(depth.Value)) depth = null;
                }
                if (color.HasValue) Compile(worker, cache, color.Value);
                if (depth.HasValue) Compile(worker, cache, depth.Value);
            }
        }, token).ConfigureAwait(false);
    }

    private Task WarmArchiveAsync(GpuDevice gpu, MapPipelineCache cache, MapPipelineArchive archive,
        Task sceneBuild, CancellationToken token)
    {
        // Metal can evict only part of a map. Watch for repeated slow compiles
        // throughout replay so a cached prefix or a single stall can't decide it.
        int slowCompiles = 0;
        for (int index = 0; index < archive.Pipelines.Length && !sceneBuild.IsCompleted; index++)
        {
            token.ThrowIfCancellationRequested();
            long started = Stopwatch.GetTimestamp();
            cache.Prime(archive.Source(index));
            if (!gpu.IsAppleSiliconMetal || Stopwatch.GetElapsedTime(started).TotalMilliseconds < 10)
                continue;
            if (++slowCompiles < 3 || index + 1 == archive.Pipelines.Length) continue;

            int next = index;
            return RunWorkersAsync(gpu, worker =>
            {
                while (!sceneBuild.IsFaulted && !sceneBuild.IsCanceled)
                {
                    token.ThrowIfCancellationRequested();
                    int i = Interlocked.Increment(ref next);
                    if (i >= archive.Pipelines.Length) break;
                    Compile(worker, cache, archive.Source(i));
                }
                return Task.CompletedTask;
            }, token);
        }
        return Task.CompletedTask;
    }

    private void Compile(MapPipelineCache worker, MapPipelineCache cache, MapPipelineSource source)
    {
        worker.PrimeDriver(source);
        lock (_preview)
            cache.Prime(source);
    }

    private static Task RunWorkersAsync(GpuDevice preview, Func<MapPipelineCache, Task> compile, CancellationToken token)
    {
        var tasks = new List<Task>();
        int workers = Slots.CurrentCount;
        for (int i = 0; i < workers; i++)
            tasks.Add(Task.Run(RunAsync, token));
        return Task.WhenAll(tasks);

        async Task RunAsync()
        {
            if (!Slots.Wait(0)) return;
            try
            {
                using var gpu = new GpuDevice();
                if (!gpu.IsAppleSiliconMetal || gpu.Samples != preview.Samples || gpu.Description != preview.Description)
                    return;
                using var resources = new GpuResources(gpu);
                await compile(new MapPipelineCache(gpu, resources)).ConfigureAwait(false);
            }
            finally
            {
                Slots.Release();
            }
        }
    }

    private MapPipelineSource? Plan(MapRsxPipelines programs, MapShaderCandidate candidate, out MapPipelineSource? depth)
    {
        depth = null;
        var execution = candidate.Execution;
        if (execution.VertexProgramIr is not { } vertex || execution.FragmentProgramIr is not { } fragment ||
            !RsxFrameSamplers.TryResolve(execution, true, true, out var frame))
            return null;
        if (_constants is null || _environment != candidate.Environment)
        {
            _environment = candidate.Environment;
            _constants = new MapRsxConstants(_environment);
        }
        Span<Vector4> rows = stackalloc Vector4[MapRsxConstants.RowCount];
        if (!_constants.TryWrite(execution, fragment, candidate.Light, candidate.World, rows))
            return null;

        var state = MapPipelines.ResolveState(candidate.State, RenderState.Default);
        return programs.Plan(vertex, fragment, state, _constants, out _, frame,
            MapPipelines.DepthState(candidate.Depth), out depth);
    }
}
