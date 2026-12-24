namespace IW4.Render.Execution;

/// <summary>
/// Renderer-owned resources that can satisfy a translated authored sampler.
/// Unknown is diagnostic-only and never satisfies a requirement.
/// </summary>
public enum ShaderRuntimeSamplerResourceKind
{
    Unknown = 0,
    SunShadowAtlas = 1,
    ModelLightingAtlas = 2,
    ProcessedFloatZ = 3,
    LightAttenuation = 4,
    SpotShadowAtlas = 5,
    CinematicPlane = 6,
    ResolvedPostSun = 7,
    Outdoor = 8
}
