using IW4.Game.Assets.TechniqueSet;
using IW4.Render.Execution;

namespace IW4.Render.Lighting;

/// <summary>
/// Identifies the native static-model lighting contract without relying on
/// technique names. The PS3 path is present only when one selected program
/// consumes the row-0x39 tile center, the row-0x21 sampler transform, and the
/// model-lighting cache volume.
/// </summary>
internal readonly record struct MapRenderStaticModelLightingContract(
    bool AddsDirectionalDiffuse,
    bool AddsDirectionalSpecular)
{
    internal static bool TryCreate(
        ShaderExecutionContract execution,
        out MapRenderStaticModelLightingContract contract)
    {
        ArgumentNullException.ThrowIfNull(execution);
        contract = default;
        if (!HasConsumedAtlasSampler(execution) ||
            !HasVertexSourceRow(execution, FrameDirectCodeConstants.StaticModelBaseLightingCoordsRowIndex) ||
            !HasPixelSourceRow(execution, FrameDirectCodeConstants.ModelLightingSamplerRowIndex))
            return false;

        bool directional = HasPixelSourceRow(execution, FrameDirectCodeConstants.DirectionalLightDirectionRowIndex);
        contract = new MapRenderStaticModelLightingContract(
            directional && HasPixelSourceRow(execution, FrameDirectCodeConstants.DirectionalLightDiffuseRowIndex),
            directional && HasPixelSourceRow(execution, FrameDirectCodeConstants.DirectionalLightSpecularRowIndex));
        return true;
    }

    private static bool HasConsumedAtlasSampler(ShaderExecutionContract execution)
    {
        ShaderRuntimeSamplerRequirement[] requirements = execution.RuntimeSamplerRequirements
            .Where(requirement =>
                requirement.CodeSamplerArgument ==
                    MaterialTextureSource.ModelLighting &&
                requirement.ResourceKind ==
                    ShaderRuntimeSamplerResourceKind
                        .ModelLightingAtlas &&
                requirement.Status ==
                    ShaderRuntimeSamplerRequirementStatus
                        .ImmutableSceneAtlasRequired &&
                execution.ProgramSamplerDestinations.Contains(requirement.Destination))
            .ToArray();
        if (requirements.Length != 1)
            return false;

        ShaderRuntimeSamplerRequirement requirement =
            requirements[0];
        return execution.CodeSamplerDestinations.Count(destination =>
            destination.ArgumentIndex == requirement.ArgumentIndex &&
            string.Equals(
                destination.ArgumentType,
                "CodePixelSampler",
                StringComparison.Ordinal) &&
            destination.Destination == requirement.Destination &&
            destination.Argument ==
                (uint)MaterialTextureSource.ModelLighting &&
            string.Equals(
                destination.TextureTarget,
                "Texture3D",
                StringComparison.Ordinal)) == 1;
    }

    private static bool HasVertexSourceRow(ShaderExecutionContract execution, ushort sourceRow) =>
        execution.ConstantDestinations.Any(destination =>
            string.Equals(
                destination.ArgumentType,
                "CodeVertexConst",
                StringComparison.Ordinal) &&
            destination.CodeConstantSourceRow == sourceRow &&
            execution.ProgramVertexConstantDestinations.Contains(destination.Destination));

    private static bool HasPixelSourceRow(ShaderExecutionContract execution, ushort sourceRow) =>
        execution.ConstantDestinations.Any(destination =>
            string.Equals(
                destination.ArgumentType,
                "CodePixelConst",
                StringComparison.Ordinal) &&
            destination.CodeConstantSourceRow == sourceRow &&
            execution.CodePixelConstantPatchPlans.Any(plan =>
                plan.ArgumentOrdinal == destination.ArgumentIndex &&
                plan.Destination == destination.Destination &&
                plan.CodeIndex == sourceRow &&
                plan.IsDirectSourceResolved));
}
