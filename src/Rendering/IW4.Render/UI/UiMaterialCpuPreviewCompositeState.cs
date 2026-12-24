using IW4.Render.Techniques;

namespace IW4.Render.UI;

/// <summary>
/// Decoded primary-color writes and blend state for the CPU Menu-preview
/// compositor. Its source colour is the proven trivial_vertcol_simple2d
/// texture-times-vertex-colour output.
/// </summary>
public sealed record UiMaterialCpuPreviewCompositeState(
    RsxColorMask ColorWriteMask,
    AlphaTestMode AlphaTest,
    CullMode CullMode,
    UiMaterialCpuPreviewBlendState Blend);
