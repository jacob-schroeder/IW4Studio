namespace IW4.Render.Execution;

/// <summary>The publication rule attached to one runtime sampler.</summary>
public enum ShaderRuntimeSamplerRequirementStatus
{
    Unknown = 0,
    SameRevisionAtlasRequired = 1,
    ImmutableSceneAtlasRequired = 2,
    SameRevisionTextureRequired = 3,
    ImmutableSceneTextureRequired = 4
}
