using IW4.Game.Assets.GfxMap;
using IW4.Game.Assets.TechniqueSet;

namespace IW4.Render.Geometry;

internal readonly record struct WorldVertexLayoutSelection(
    MaterialWorldVertexFormat? LogicalFormat,
    int BackendRow,
    string Label)
{
    public bool IsResolved =>
        LogicalFormat.HasValue && WorldVertexLayout.HasBackendRow(BackendRow);

    public string FormatText => LogicalFormat.HasValue
        ? BackendRow >= 0
            ? $"{LogicalFormat.Value}/backendRow{BackendRow}"
            : LogicalFormat.Value.ToString()
        : string.Empty;

    public static WorldVertexLayoutSelection Unresolved(
        MaterialWorldVertexFormat? logicalFormat) =>
        new(logicalFormat, -1, "unresolved");
}
