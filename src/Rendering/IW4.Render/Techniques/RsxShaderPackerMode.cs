namespace IW4.Render.Techniques;

/// <summary>
/// Operational lowering for the authored RSX shader-packer state, including
/// FP32 suppression and the pre-blend transfer order.
/// </summary>
internal enum RsxShaderPackerMode
{
    DisabledByState = 0,
    LinearToSrgbProgramEpilogue,
    PremultipliedLinearToSrgbProgramEpilogue,
    SuppressedForFp32Exports,
    SuppressedForDiagnosticOutput
}
