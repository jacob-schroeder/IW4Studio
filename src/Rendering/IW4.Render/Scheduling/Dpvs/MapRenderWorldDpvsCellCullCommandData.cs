namespace IW4.Render.Scheduling.Dpvs;

/// <summary>PS3 Event 0x0D retains a byte-sized plane count within the 0x800-plane scratch buffer.</summary>
internal readonly struct MapRenderWorldDpvsCellCullCommandData
{
    private const int MaximumPlaneCount = 0x800;

    public MapRenderWorldDpvsCellCullCommandData(
        int cellIndex,
        MapRenderWorldDpvsCommandPlaneSet planeSet,
        int frustumPlaneCount)
    {
        if (cellIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(cellIndex));
        ArgumentNullException.ThrowIfNull(planeSet);
        if (planeSet.Count > MaximumPlaneCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(planeSet),
                "The PS3 child-plane scratch supports zero through 0x800 planes.");
        }
        if ((uint)frustumPlaneCount > (uint)planeSet.Count)
            throw new ArgumentOutOfRangeException(nameof(frustumPlaneCount));

        CellIndex = cellIndex;
        PlaneSet = planeSet;
        FrustumPlaneCount = frustumPlaneCount;
    }

    public int CellIndex { get; }

    public MapRenderWorldDpvsCommandPlaneSet PlaneSet { get; }

    public int FrustumPlaneCount { get; }

    public int Event0DPlaneCount => unchecked((byte)PlaneSet.Count);

    public ReadOnlySpan<MapRenderWorldDpvsClipPlane> Event0DPlaneSpan =>
        PlaneSet.Span[..Event0DPlaneCount];
}
