using IW4.Render.Geometry;

namespace IW4.Render.SceneBuilding.Batching;

/// <summary>
/// Emits one run per non-empty static-model group. WebGPU can draw all instances
/// together without splitting at the PS3 command limit of 128 instances.
/// All authored passes in a group share the same ordered instances.
/// </summary>
internal static class MapRenderStaticModelRunPlanner
{
    private const int MaximumNativeLodIndex = 3;
    private static readonly IComparer<MapRenderStaticModelInstance> InstanceOrder =
        Comparer<MapRenderStaticModelInstance>.Create(CompareInstanceKeys);

    internal static MapRenderStaticModelRunPlan Create(
        IReadOnlyList<MapRenderInstancedTexturedBatch> sourceBatches)
    {
        ArgumentNullException.ThrowIfNull(sourceBatches);

        var groups = sourceBatches
            .Select((batch, ordinal) => (Key: GetGroupKey(batch, ordinal), Batch: batch))
            .GroupBy(source => source.Key, source => source.Batch);
        var output = new List<MapRenderInstancedTexturedBatch>(sourceBatches.Count);
        int sourceGroupCount = 0;
        int selectedInstanceCount = 0;
        int runCount = 0;
        int largestRunInstanceCount = 0;
        foreach (var group in groups)
        {
            sourceGroupCount++;
            if (group.Key.LodIndex is < 0 or > MaximumNativeLodIndex)
            {
                throw new InvalidDataException(
                    $"Static-model draw group {group.Key} has LOD {group.Key.LodIndex} outside the Event22 range 0 through {MaximumNativeLodIndex}.");
            }

            // OrderBy is stable, preserving the source order of equal pass indices.
            MapRenderInstancedTexturedBatch[] passes = group
                .OrderBy(batch => batch.Pass.TechniquePass.PassIndex)
                .ToArray();
            IReadOnlyList<MapRenderStaticModelInstance> instances = ResolveInstances(group.Key, passes);
            if (instances.Count == 0)
                continue;

            selectedInstanceCount = checked(selectedInstanceCount + instances.Count);
            largestRunInstanceCount = Math.Max(largestRunInstanceCount, instances.Count);
            foreach (MapRenderInstancedTexturedBatch batch in passes)
            {
                output.Add(batch.EditorDrawGroupId == runCount && ReferenceEquals(batch.Instances, instances)
                    ? batch
                    : batch with { Instances = instances, EditorDrawGroupId = runCount });
            }
            runCount++;
        }

        return new MapRenderStaticModelRunPlan(
            output.ToArray(), sourceBatches.Count, sourceGroupCount,
            selectedInstanceCount, runCount, largestRunInstanceCount);
    }

    private static StaticModelDrawGroupKey GetGroupKey(MapRenderInstancedTexturedBatch batch, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(batch);
        bool grouped = batch.EditorDrawGroupId >= 0;
        return new StaticModelDrawGroupKey(
            grouped ? batch.EditorDrawGroupId : null,
            grouped ? -1 : ordinal,
            batch.LodIndex,
            batch.SceneLightIndex);
    }

    private static IReadOnlyList<MapRenderStaticModelInstance> ResolveInstances(
        StaticModelDrawGroupKey group,
        MapRenderInstancedTexturedBatch[] passes)
    {
        var first = passes[0].Instances;
        for (int index = 0; index < first.Count; index++)
        {
            if (first[index].PrimaryLightIndex != group.SceneLightIndex)
            {
                throw new InvalidDataException(
                    $"Static-model draw group {group} mixes instance primary lights in scene-light bucket {group.SceneLightIndex}.");
            }
        }

        IReadOnlyList<MapRenderStaticModelInstance> ordered = OrderInstances(first);
        for (int passIndex = 1; passIndex < passes.Length; passIndex++)
        {
            var candidate = passes[passIndex].Instances;
            if (HaveSameInstanceSequence(candidate, first))
                continue;
            if (candidate.Count != ordered.Count || !HaveSameInstanceSequence(OrderInstances(candidate), ordered))
            {
                throw new InvalidDataException(
                    $"Static-model draw group {group} has misaligned authored pass instances.");
            }
        }
        return ordered;
    }

    private static IReadOnlyList<MapRenderStaticModelInstance> OrderInstances(
        IReadOnlyList<MapRenderStaticModelInstance> instances)
    {
        for (int index = 1; index < instances.Count; index++)
        {
            if (CompareInstanceKeys(instances[index - 1], instances[index]) > 0)
                return instances.Order(InstanceOrder).ToArray();
        }
        return instances;
    }

    private static bool HaveSameInstanceSequence(
        IReadOnlyList<MapRenderStaticModelInstance> candidate,
        IReadOnlyList<MapRenderStaticModelInstance> expected)
    {
        if (candidate.Count != expected.Count)
            return false;

        for (int index = 0; index < candidate.Count; index++)
        {
            if (candidate[index] != expected[index])
                return false;
        }

        return true;
    }

    private static int CompareInstanceKeys(
        MapRenderStaticModelInstance first,
        MapRenderStaticModelInstance second)
    {
        int comparison = first.ObjectIndex.CompareTo(second.ObjectIndex);
        if (comparison != 0)
            return comparison;
        comparison = first.SurfaceIndex.CompareTo(second.SurfaceIndex);
        if (comparison != 0)
            return comparison;
        comparison = first.PrimaryLightIndex.CompareTo(
            second.PrimaryLightIndex);
        if (comparison != 0)
            return comparison;
        comparison = first.ReflectionProbeIndex.CompareTo(
            second.ReflectionProbeIndex);
        if (comparison != 0)
            return comparison;
        comparison = first.CameraRegion.CompareTo(second.CameraRegion);
        if (comparison != 0)
            return comparison;
        comparison = StringComparer.Ordinal.Compare(
            first.Name,
            second.Name);
        return comparison != 0
            ? comparison
            : StringComparer.Ordinal.Compare(
                first.AuthoredMaterialName,
                second.AuthoredMaterialName);
    }
}
