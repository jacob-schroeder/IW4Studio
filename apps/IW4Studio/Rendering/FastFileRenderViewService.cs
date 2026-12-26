using IW4.Game.Assets.ColMap;
using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.GameMap;
using IW4.Loaders.Database;
using IW4.Render;
using IW4.Render.Assets;
using IW4.Render.SceneBuilding;
using IW4.Render.Transforms;
using IW4.Studio.Desktop.Views;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering;

internal sealed class FastFileRenderViewService : IDisposable
{
    private const int MaxRuntimeStabilityBuildAttempts = 3;

    private readonly MapSceneBuilder _sceneBuilder = new();
    private readonly Lock _sceneBuilderLock = new();
    private readonly Lock _sceneBuildCacheLock = new();
    private readonly Dictionary<SceneBuildCacheKey, SceneBuildCacheEntry>
        _sceneBuilds = [];
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private bool _disposed;

    internal static string? GetUnavailableReason(FastFileWorkspace workspace)
    {
        WorkspaceZone? target = workspace.LoadedZones.SingleOrDefault(zone => zone.IsTarget);
        if (target is null)
            return "Open a fastfile containing a map to use Live Preview.";
        if (!target.IsActive)
            return "The target fastfile is no longer active.";

        bool hasWorld = target.LoadResult.LoadedAssets.Any(asset => asset.Asset is GfxWorldAsset);
        if (hasWorld)
            return null;
        return target.LoadResult.LoadedAssets.Any(asset => asset.Asset is ClipMapAsset)
            ? null
            : "The target fastfile contains neither a GfxWorld nor a ClipMap asset.";
    }

    private RenderViewSceneBuildResult BuildSceneCore(
        FastFileWorkspace workspace,
        Action<string> progress,
        Action<MapShaderCandidate>? publishShader,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        void ReportProgress(string message)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress(message);
        }

        LoadedXZone loadedZone = workspace.LoadedZone;
        GfxWorldAsset? gfxWorld = workspace.GetSingleTargetAsset<GfxWorldAsset>();
        ClipMapAsset? clipMap = workspace.GetSingleTargetAsset<ClipMapAsset>();
        var assetSource = new RenderAssetSource(
            loadedZone.Context.Blocks,
            loadedZone.Context.AssetPool,
            loadedZone.Context.GfxImagesByAddress,
            loadedZone.LoadedAssets,
            loadedZone.XAssetList.Assets);
        var (mapView, playerStarts) = NativeMapRenderCamera.SelectMapView(
            gfxWorld?.Name, clipMap?.MapEnts?.EntityString,
            workspace.GetSingleTargetAsset<GameWorldSpAsset>()?.Path.Nodes);
        var input = new MapRenderInput(
            assetSource,
            loadedZone.Context.AssetRuntimeLifecycle.GfxWorld,
            workspace.Document.Request.Path,
            gfxWorld,
            clipMap,
            ReportProgress)
        {
            EditorPreviewEye = mapView is { } view ? RenderCoordinateConverter.RenderToGamePosition(view.Position) : null,
            ImagePayloadResolver = loadedZone.ImagePayloadResolver,
            ShaderCandidate = publishShader,
            BuildProfile = MapRenderSceneBuildProfile.InteractiveNative
        };

        MapRenderScene scene;
        lock (_sceneBuilderLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scene = _sceneBuilder.Build(input);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new RenderViewSceneBuildResult(scene, NativeMapRenderCamera.CreateInitial(scene.CameraBounds, mapView),
            playerStarts);
    }

    // A window can cancel its wait without cancelling other windows' shared build.
    internal async Task<RenderViewSceneBuildResult> BuildSceneAsync(
        FastFileWorkspace workspace,
        Action<string> progress,
        Action<MapShaderCandidate>? publishShader,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (GetUnavailableReason(workspace) is { } reason)
            return new RenderViewSceneBuildResult(reason);

        for (int attempt = 1;
             attempt <= MaxRuntimeStabilityBuildAttempts;
             attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SceneBuildCacheKey key = SceneBuildCacheKey.Capture(workspace);
            long textureRevision = CaptureWorldTextureRevision(workspace);
            SceneBuildCacheEntry entry;
            lock (_sceneBuildCacheLock)
            {
                ThrowIfDisposed();
                RemoveTerminalSceneBuildsExcept(key);
                if (!_sceneBuilds.TryGetValue(key, out var cached) ||
                    !cached.CanServe(textureRevision))
                {
                    CancellationToken lifetime = _lifetimeCancellation.Token;
                    cached = new SceneBuildCacheEntry(
                        report => BuildSceneCore(workspace, report, publishShader, lifetime),
                        lifetime);
                    _sceneBuilds[key] = cached;
                }

                entry = cached;
            }

            RenderViewSceneBuildResult result =
                await entry.JoinAsync(progress, cancellationToken)
                    .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (key == SceneBuildCacheKey.Capture(workspace) &&
                result.MatchesTextureRevision(CaptureWorldTextureRevision(workspace)))
            {
                return result;
            }

            progress("runtime assets changed while the render scene was building; refreshing");
            lock (_sceneBuildCacheLock)
            {
                if (_sceneBuilds.TryGetValue(key, out var cached) &&
                    ReferenceEquals(cached, entry))
                {
                    _sceneBuilds.Remove(key);
                }
            }
        }

        throw new InvalidOperationException(
            "Runtime map assets changed during three consecutive render-scene builds. Wait for the current asset refresh to finish, then try Render Map again.");
    }

    public void Dispose()
    {
        Task<RenderViewSceneBuildResult>[] activeBuilds;
        lock (_sceneBuildCacheLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            activeBuilds = _sceneBuilds.Values
                .Select(entry => entry.BuildTask)
                .ToArray();
            _sceneBuilds.Clear();
        }

        // Scene construction observes this token through its existing
        // progress checkpoints, including the long world/static loops.
        _lifetimeCancellation.Cancel();
        // Waiting windows handle build failures. The workspace must outlive every build.
        Task pending = Task.WhenAll(activeBuilds);
        pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        _lifetimeCancellation.Dispose();
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(_disposed, this);

    private void RemoveTerminalSceneBuildsExcept(SceneBuildCacheKey keep)
    {
        foreach (var pair in _sceneBuilds.ToArray())
        {
            if (pair.Key == keep ||
                !pair.Value.BuildTask.IsCompleted)
            {
                continue;
            }

            _sceneBuilds.Remove(pair.Key);
        }
    }

    private static long CaptureWorldTextureRevision(
        FastFileWorkspace workspace) =>
        workspace.LoadedZone.Context.AssetRuntimeLifecycle.GfxWorld
            .TextureState?.Revision ?? -1;
}
