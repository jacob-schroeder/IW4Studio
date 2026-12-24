using IW4.Render;
using IW4.Render.WebGpu.Graphics;
using IW4.Render.WebGpu.Maps;
using IW4.Studio.Desktop.Persistence;
using Silk.NET.Core.Contexts;

namespace IW4.Studio.Desktop.Rendering;

// A preview borrows the whole device exclusively. Only the pipelines outlive
// the window. Geometry, textures, bind groups and timers belong to its renderer.
internal sealed class LivePreviewDevice : IDisposable
{
    private readonly GpuResources _resources;
    private readonly MapPipelineCache _pipelines;
    private readonly string _sourcePath;
    private MapPipelineArchive? _archive;

    internal GpuDevice Gpu { get; }
    internal int Generation { get; } = MapPipelineStore.Generation;

    internal LivePreviewDevice(INativeWindow native, nint metalLayer, string sourcePath)
    {
        _sourcePath = sourcePath;
        Gpu = new GpuDevice(native, metalLayer);
        _resources = new GpuResources(Gpu);
        _pipelines = new MapPipelineCache(Gpu, _resources);
    }

    internal async Task WarmAsync(Task sceneBuild, MapPipelineWarmup warmup, CancellationToken cancellationToken)
    {
        try
        {
            if (_pipelines.Count != 0 || sceneBuild.IsCompleted) return;
            _archive = MapPipelineStore.Read(_sourcePath);
            await warmup.RunAsync(Gpu, _pipelines, _archive, sceneBuild, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Stop accepting predictions even when no worker could be rented.
            warmup.Complete();
        }
    }

    internal WebGpuMapRenderer CreateRenderer(MapRenderScene scene, CancellationToken cancellationToken)
    {
        var renderer = new WebGpuMapRenderer(Gpu, _pipelines, scene, cancellationToken);
        try
        {
            var current = _pipelines.Complete();
            cancellationToken.ThrowIfCancellationRequested();
            if (_archive is null || !current.Pipelines.AsSpan().SequenceEqual(_archive.Pipelines) ||
                !current.Shaders.AsSpan().SequenceEqual(_archive.Shaders))
            {
                MapPipelineStore.Save(_sourcePath, current, Generation);
            }
            _archive = current;
            return renderer;
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _resources.Dispose();
        Gpu.Dispose();
    }
}
