using IW4.Game.Assets.GfxMap;
using IW4.Render.Scheduling.Clear;

namespace IW4.Render.Scheduling.Dpvs;

/// <summary>
/// Strict PS3 normal-camera DPVS composition. Camera view zero is produced by
/// portal traversal; views one and two are produced from one exact
/// R_SetupSunShadowMaps frame. Missing upstream state fails closed.
/// </summary>
internal sealed class MapRenderWorldDpvsNormalCameraVisibilityProvider
{
    private readonly string _producerIdentity;
    private readonly long _sourceRevision;
    private readonly MapRenderWorldDpvsSunShadowFullSetupState _setup;
    private readonly object _workingSetGate = new();
    private MapRenderWorldDpvsWorkingSet? _workingSet;

    internal MapRenderWorldDpvsNormalCameraVisibilityProvider(
        string producerIdentity, long sourceRevision, MapRenderWorldDpvsSunShadowFullSetupState setup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(producerIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceRevision);
        ArgumentNullException.ThrowIfNull(setup);
        _producerIdentity = producerIdentity;
        _sourceRevision = sourceRevision;
        _setup = setup;
    }

    internal MapRenderWorldDpvsVisibilityBuildResult Build(
        GfxWorldAsset world,
        RenderCamera camera,
        MapRenderPixelExtent framebufferExtent,
        MapRenderNormalCameraFarPlaneState farPlane,
        out MapRenderWorldDpvsSunShadowFrame? sunFrame)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(farPlane);
        lock (_workingSetGate)
        {
            if (_workingSet is null ||
                !ReferenceEquals(_workingSet.Topology.World, world))
            {
                _workingSet = new(world);
            }
            return BuildCore(
                world,
                camera,
                framebufferExtent,
                farPlane,
                _workingSet,
                out sunFrame);
        }
    }

    private MapRenderWorldDpvsVisibilityBuildResult BuildCore(
        GfxWorldAsset world,
        RenderCamera camera,
        MapRenderPixelExtent framebufferExtent,
        MapRenderNormalCameraFarPlaneState farPlane,
        MapRenderWorldDpvsWorkingSet workingSet,
        out MapRenderWorldDpvsSunShadowFrame? sunFrame)
    {
        sunFrame = null;
        MapRenderWorldDpvsCameraTraversalBuildResult cameraResult =
            MapRenderWorldDpvsCameraTraversalProducer.Build(
                world,
                camera,
                framebufferExtent,
                farPlane,
                MapRenderWorldDpvsPortalTraversalSettings.Ps3Default,
                workingSet);
        if (cameraResult.Traversal is not { } cameraTraversal)
        {
            var failure = cameraResult.Failure ??
                throw new InvalidOperationException("Camera traversal returned neither a result nor a failure.");
            return Failed(new(
                MapRenderWorldDpvsVisibilityFailureKind.CameraTraversalFailed,
                failure.Detail,
                MapRenderWorldDpvsViewIndex.Camera,
                CameraTraversalFailure: failure.Kind));
        }

        MapRenderWorldDpvsSunShadowFrameBuildResult frameResult =
            MapRenderWorldDpvsSunShadowFullPlaneProducer.Build(
                _producerIdentity, _sourceRevision, world, cameraTraversal.CameraFrame, _setup);
        if (frameResult.Frame is not { } frame)
        {
            var failure = frameResult.Failure ??
                throw new InvalidOperationException("Sun-shadow frame returned neither a result nor a failure.");
            return Failed(new(
                MapRenderWorldDpvsVisibilityFailureKind
                    .SunShadowFrameBuildFailed,
                failure.Detail,
                failure.ViewIndex,
                SunShadowFrameFailure: failure.Kind));
        }

        MapRenderWorldDpvsSunShadowTraversalBuildResult shadowResult =
            MapRenderWorldDpvsSunShadowTraversalProducer.Build(
                world,
                frame,
                workingSet);
        if (shadowResult.Traversal is not { } shadowTraversal)
        {
            var failure = shadowResult.Failure ??
                throw new InvalidOperationException("Sun-shadow traversal returned neither a result nor a failure.");
            return Failed(new(
                MapRenderWorldDpvsVisibilityFailureKind
                    .SunShadowTraversalFailed,
                failure.Detail,
                failure.ViewIndex,
                SunShadowTraversalFailure: failure.Kind));
        }

        var result = MapRenderWorldDpvsVisibilityProducer.Build(
            world,
            camera,
            cameraTraversal,
            shadowTraversal,
            frame.Projection,
            workingSet);
        if (result.IsSuccess)
            sunFrame = frame;
        return result;
    }

    private static MapRenderWorldDpvsVisibilityBuildResult Failed(
        MapRenderWorldDpvsVisibilityFailure failure) => new(
            null,
            null,
            [],
            [failure]);
}
