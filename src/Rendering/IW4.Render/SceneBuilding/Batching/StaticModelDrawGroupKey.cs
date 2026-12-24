namespace IW4.Render.SceneBuilding.Batching;

internal readonly record struct StaticModelDrawGroupKey(
    int? DrawGroupId,
    int UngroupedSourceOrdinal,
    int LodIndex,
    byte SceneLightIndex)
{
    public override string ToString() => DrawGroupId?.ToString() ?? $"source {UngroupedSourceOrdinal}";
}
