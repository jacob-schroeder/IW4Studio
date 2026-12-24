namespace IW4.Render.Scheduling.Dpvs;

public sealed class MapRenderWorldDpvsCameraSkyVisibility
{
    private readonly uint[] _surfaceBits;

    internal MapRenderWorldDpvsCameraSkyVisibility(
        uint[] surfaceBits,
        int surfaceCount)
    {
        _surfaceBits = (uint[])surfaceBits.Clone();
        SurfaceCount = surfaceCount;
    }

    public int SurfaceCount { get; }

    internal ReadOnlySpan<uint> SurfaceBitSpan => _surfaceBits;
}
