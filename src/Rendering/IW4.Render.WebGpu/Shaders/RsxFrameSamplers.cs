using IW4.Render.Execution;

namespace IW4.Render.WebGpu.Shaders;

// These inputs are produced per frame and therefore live alongside the
// camera uniforms, outside the immutable material bind group.
internal readonly record struct RsxFrameSamplers(int? ProcessedFloatZ, int? ResolvedPostSun)
{
    internal static bool TryResolve(ShaderExecutionContract execution, bool depthAvailable, bool postSunAvailable,
        out RsxFrameSamplers frame)
    {
        frame = default;
        foreach (var requirement in execution.RuntimeSamplerRequirements)
        {
            switch (requirement.ResourceKind)
            {
                case ShaderRuntimeSamplerResourceKind.ProcessedFloatZ:
                    if (!depthAvailable || frame.ProcessedFloatZ.HasValue)
                        return false;
                    frame = frame with { ProcessedFloatZ = requirement.Destination };
                    break;
                case ShaderRuntimeSamplerResourceKind.ResolvedPostSun:
                    if (!postSunAvailable || frame.ResolvedPostSun.HasValue)
                        return false;
                    frame = frame with { ResolvedPostSun = requirement.Destination };
                    break;
            }
        }
        return true;
    }
}
