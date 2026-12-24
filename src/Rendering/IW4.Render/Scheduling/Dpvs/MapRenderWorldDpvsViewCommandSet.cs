namespace IW4.Render.Scheduling.Dpvs;

/// <summary>
/// Commands emitted by one exact DPVS traversal producer. A camera command
/// set records the resolver cell used to begin portal traversal.
/// </summary>
public sealed class MapRenderWorldDpvsViewCommandSet
{
    private readonly MapRenderWorldDpvsCellCullCommandData[] _commandData;

    internal MapRenderWorldDpvsViewCommandSet(
        MapRenderWorldDpvsViewIndex viewIndex,
        MapRenderWorldDpvsCommandOrigin origin,
        IReadOnlyList<MapRenderWorldDpvsCellCullCommandData> commands,
        int? cameraStartCellIndex = null)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ValidateRole(
            viewIndex,
            origin,
            commands.Count,
            cameraStartCellIndex);
        ViewIndex = viewIndex;
        Origin = origin;
        CameraStartCellIndex = cameraStartCellIndex;
        _commandData = commands.ToArray();
    }

    public MapRenderWorldDpvsViewIndex ViewIndex { get; }

    public MapRenderWorldDpvsCommandOrigin Origin { get; }

    public int? CameraStartCellIndex { get; }

    internal ReadOnlySpan<MapRenderWorldDpvsCellCullCommandData> CommandSpan =>
        _commandData;

    private static void ValidateRole(
        MapRenderWorldDpvsViewIndex viewIndex,
        MapRenderWorldDpvsCommandOrigin origin,
        int commandCount,
        int? cameraStartCellIndex)
    {
        if (!Enum.IsDefined(viewIndex))
            throw new ArgumentOutOfRangeException(nameof(viewIndex));
        if (!Enum.IsDefined(origin))
            throw new ArgumentOutOfRangeException(nameof(origin));
        bool isCamera = viewIndex == MapRenderWorldDpvsViewIndex.Camera;
        if (isCamera !=
            (origin == MapRenderWorldDpvsCommandOrigin.CameraPortalTraversal))
        {
            throw new ArgumentException(
                "Camera view zero requires portal provenance; secondary views require sun-frustum provenance.",
                nameof(origin));
        }
        if (isCamera && commandCount == 0)
        {
            throw new ArgumentException(
                "The operational camera portal traversal must emit at least one cell command.",
                "commands");
        }
        if (isCamera)
        {
            if (cameraStartCellIndex is null or < -1)
                throw new ArgumentOutOfRangeException(nameof(cameraStartCellIndex));
        }
        else if (cameraStartCellIndex is not null)
        {
            throw new ArgumentException(
                "A secondary frustum traversal has no camera portal start cell.",
                nameof(cameraStartCellIndex));
        }
    }
}
