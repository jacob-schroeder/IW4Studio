using IW4.Render.Shaders;

namespace IW4.Render.Techniques;

internal static class RsxShaderPacker
{
    internal static RsxShaderPackerMode Resolve(
        uint fragmentProgramControl,
        RenderState state,
        bool suppressForDiagnosticOutput)
    {
        if (!state.ShaderPackerSrgbEnabled)
            return RsxShaderPackerMode.DisabledByState;

        // Integer render targets ignore NV4097_SET_SHADER_PACKER for
        // CELL_GCM_SHADER_CONTROL_32_BITS_EXPORTS (control bit 0x40).
        if (((RsxFragmentProgramControlFlags)fragmentProgramControl &
             RsxFragmentProgramControlFlags.Exports32Bit) != 0)
            return RsxShaderPackerMode.SuppressedForFp32Exports;
        if (suppressForDiagnosticOutput)
            return RsxShaderPackerMode.SuppressedForDiagnosticOutput;

        return RequiresPremultipliedSourceRgb(state)
            ? RsxShaderPackerMode.PremultipliedLinearToSrgbProgramEpilogue
            : RsxShaderPackerMode.LinearToSrgbProgramEpilogue;
    }

    internal static bool ConvertsToSrgb(RsxShaderPackerMode mode) =>
        mode is RsxShaderPackerMode.LinearToSrgbProgramEpilogue or
            RsxShaderPackerMode.PremultipliedLinearToSrgbProgramEpilogue;

    // Generic shaders start with straight color. They must reproduce the
    // authored blend input even when the sRGB conversion is disabled.
    internal static bool RequiresPremultipliedSourceRgb(RenderState state) =>
        state.BlendEnabled &&
        state.BlendEquationRgb == RsxBlendEquation.Add &&
        state.BlendSourceRgb == RsxBlendFactor.One &&
        state.BlendDestinationRgb == RsxBlendFactor.OneMinusSourceAlpha;
}
