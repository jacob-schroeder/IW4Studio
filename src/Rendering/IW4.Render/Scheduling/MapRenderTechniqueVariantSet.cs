namespace IW4.Render.Scheduling;

/// <summary>
/// All page/allocation technique results for one authored primary-light
/// index. Separate world and static-model collections preserve native row
/// ownership even when two conditions happen to select the same slot.
/// </summary>
public sealed class MapRenderTechniqueVariantSet
{
    internal MapRenderTechniqueVariantSet(
        int primaryLightIndex,
        int baseSceneLightVariant,
        bool rawCanUseShadowMap,
        bool canPrepareShadowAllocatedVariant,
        IReadOnlyList<MapRenderTechniqueVariant> worldVariants,
        IReadOnlyList<MapRenderTechniqueVariant> staticModelVariants)
    {
        if (primaryLightIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(primaryLightIndex));
        ArgumentNullException.ThrowIfNull(worldVariants);
        ArgumentNullException.ThrowIfNull(staticModelVariants);

        PrimaryLightIndex = primaryLightIndex;
        BaseSceneLightVariant = baseSceneLightVariant;
        RawCanUseShadowMap = rawCanUseShadowMap;
        CanPrepareShadowAllocatedVariant =
            canPrepareShadowAllocatedVariant;
        WorldVariants = Array.AsReadOnly(worldVariants.ToArray());
        StaticModelVariants = Array.AsReadOnly(staticModelVariants.ToArray());
    }

    public int PrimaryLightIndex { get; }

    public int BaseSceneLightVariant { get; }

    /// <summary>
    /// Exact loaded ComPrimaryLight.CanUseShadowMap byte projected to bool.
    /// The dedicated directional-sun producer does not derive its ownership
    /// from this byte.
    /// </summary>
    public bool RawCanUseShadowMap { get; }

    /// <summary>
    /// Whether an allocated (+3) sidecar is retained for a supported runtime
    /// producer. This does not indicate current-frame allocation/readiness.
    /// </summary>
    public bool CanPrepareShadowAllocatedVariant { get; }

    public IReadOnlyList<MapRenderTechniqueVariant> WorldVariants { get; }

    public IReadOnlyList<MapRenderTechniqueVariant> StaticModelVariants
        { get; }
}
