using IW4.Render.Shaders;

namespace IW4.Render.Execution;

public enum ShaderExecutionPurpose
{
    CameraColor,
    DepthOnly
}

public sealed record ShaderExecutionContract(
    ShaderProgramIdentity VertexProgram,
    ShaderProgramIdentity PixelProgram,
    string VertexDeclarationIdentity,
    IReadOnlyList<ShaderVertexInputBinding> VertexInputs,
    IReadOnlyList<ShaderSamplerDestination> MaterialSamplerDestinations,
    IReadOnlyList<ShaderSamplerDestination> CustomSamplerDestinations,
    IReadOnlyList<ShaderSamplerDestination> CodeSamplerDestinations,
    IReadOnlyList<ShaderRuntimeSamplerRequirement>
        RuntimeSamplerRequirements,
    IReadOnlyList<int> ProgramSamplerDestinations,
    IReadOnlyList<int> ProgramVertexConstantDestinations,
    IReadOnlyList<ShaderConstantDestination> ConstantDestinations,
    IReadOnlyList<EmbeddedVertexConstant> EmbeddedVertexConstants,
    IReadOnlyList<CodePixelConstantPatchPlan>
        CodePixelConstantPatchPlans,
    uint FragmentProgramControl,
    string FragmentExportPrecision,
    bool FragmentDepthExportEnabled,
    IReadOnlyList<ShaderFragmentExport> FragmentColorExports,
    string ProgramCacheKey,
    bool ProgramIrReady,
    bool VertexInputPayloadReady,
    bool RendererProgramReady,
    IReadOnlyList<string> RendererBlockers)
{
    public ShaderExecutionPurpose Purpose { get; init; } =
        ShaderExecutionPurpose.CameraColor;

    /// <summary>
    /// Exact backend-neutral vertex IR used to produce this contract.
    /// </summary>
    public RsxVertexProgramIr? VertexProgramIr { get; init; }

    /// <summary>
    /// Exact backend-neutral fragment IR used to produce this contract.
    /// </summary>
    public RsxFragmentProgramIr? FragmentProgramIr { get; init; }

    /// <summary>
    /// Programs that depend on runtime samplers require draw-time resource validation.
    /// </summary>
    public bool ProgramExecutionReady =>
        RendererProgramReady && RuntimeSamplerRequirements.Count == 0;

    public string ProgramExecutionStatus => ProgramExecutionReady
        ? "RENDERER_PROGRAM_EXECUTION_READY"
        : !RendererProgramReady
            ? $"RENDERER_PROGRAM_EXECUTION_BLOCKED:{string.Join('|', RendererBlockers)}"
            : $"RENDERER_RUNTIME_SAMPLERS_DEFERRED:{string.Join('|', RuntimeSamplerRequirements.Select(requirement => $"{requirement.ResourceKind}@{requirement.Destination}:{requirement.Status}"))}";
}
