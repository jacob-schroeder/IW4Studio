namespace IW4.Render.Scheduling;

using IW4.Game.Assets.ComWorld;

/// <summary>
/// Immutable selector inputs reconstructed from the loaded ComWorld primary
/// lights. The base columns and shadow-map eligibility bytes are asset state;
/// the final per-frame shadow-map bits are deliberately not stored here.
/// </summary>
public sealed class MapRenderSceneLightSelectorAssetState
{
    private readonly byte[] _baseColumnByLight;
    private readonly byte[] _canUseShadowMapByLight;

    internal MapRenderSceneLightSelectorAssetState(
        ReadOnlySpan<byte> baseColumnByLight,
        ReadOnlySpan<byte> canUseShadowMapByLight)
    {
        if (baseColumnByLight.Length != canUseShadowMapByLight.Length)
        {
            throw new ArgumentException(
                "Base-column and shadow-eligibility storage must describe the same scene lights.",
                nameof(canUseShadowMapByLight));
        }

        if (baseColumnByLight.Length > MapRenderDrawMethod.PageLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(baseColumnByLight),
                $"The PS3 selector page can address at most {MapRenderDrawMethod.PageLength} scene lights.");
        }

        _baseColumnByLight = baseColumnByLight.ToArray();
        _canUseShadowMapByLight = canUseShadowMapByLight.ToArray();
        BaseColumnByLight = Array.AsReadOnly(_baseColumnByLight);
        CanUseShadowMapByLight = Array.AsReadOnly(_canUseShadowMapByLight);
    }

    /// <summary>
    /// ComPrimaryLight.Type bytes used as the unshadowed selector columns.
    /// </summary>
    public IReadOnlyList<byte> BaseColumnByLight { get; }

    /// <summary>
    /// ComPrimaryLight.CanUseShadowMap bytes retained as eligibility metadata.
    /// These bytes do not say that a light has a shadow map in the current frame.
    /// </summary>
    public IReadOnlyList<byte> CanUseShadowMapByLight { get; }

    public int SceneLightCount => _baseColumnByLight.Length;

    /// <summary>
    /// Returns whether the loaded light has a supported producer for the runtime
    /// selector's shadow-allocated (+3) column. Directional light type 1 owns
    /// the dedicated sun-shadow producer; type-2 spot lights additionally
    /// require the raw ComPrimaryLight.CanUseShadowMap eligibility byte. This
    /// is preparation metadata only and never asserts that a map exists in the
    /// current frame.
    /// </summary>
    public bool CanPrepareShadowAllocatedVariant(int lightIndex)
    {
        if ((uint)lightIndex >= (uint)SceneLightCount)
            throw new ArgumentOutOfRangeException(nameof(lightIndex));

        return _baseColumnByLight[lightIndex] ==
                (byte)GfxLightType.Directional ||
            (_baseColumnByLight[lightIndex] == (byte)GfxLightType.Spot &&
             _canUseShadowMapByLight[lightIndex] != 0);
    }
}
