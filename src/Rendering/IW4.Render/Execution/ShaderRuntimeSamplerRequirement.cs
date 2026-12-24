using IW4.Game.Assets.TechniqueSet;

namespace IW4.Render.Execution;

/// <summary>
/// Immutable requirement retained by the scene contract. It describes the
/// authored destination/resource semantics and the exact runtime publication
/// needed before drawing; it does not itself indicate that the resource exists.
/// </summary>
public sealed record ShaderRuntimeSamplerRequirement(
    int ArgumentIndex,
    ushort Destination,
    MaterialTextureSource CodeSamplerArgument,
    ShaderRuntimeSamplerResourceKind ResourceKind,
    ShaderRuntimeSamplerRequirementStatus Status,
    string ResourceIdentity);
