namespace IW4.Render;

/// <summary>Logical scene target and physical presentation dimensions.</summary>
public readonly record struct MapRenderSurfaceExtents
{
    public MapRenderSurfaceExtents(
        MapRenderPixelExtent sceneTarget,
        MapRenderPixelExtent hostFramebuffer)
    {
        if (sceneTarget.Width <= 0 || sceneTarget.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(sceneTarget));
        if (hostFramebuffer.Width <= 0 || hostFramebuffer.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(hostFramebuffer));

        SceneTarget = sceneTarget;
        HostFramebuffer = hostFramebuffer;
    }

    public MapRenderPixelExtent SceneTarget { get; }

    public MapRenderPixelExtent HostFramebuffer { get; }
}
