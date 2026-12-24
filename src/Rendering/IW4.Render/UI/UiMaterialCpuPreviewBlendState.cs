using IW4.Render.Techniques;

namespace IW4.Render.UI;

public readonly record struct UiMaterialCpuPreviewBlendState(
    bool IsEnabled,
    RsxBlendEquation RgbEquation,
    RsxBlendEquation AlphaEquation,
    RsxBlendFactor SourceRgbFactor,
    RsxBlendFactor DestinationRgbFactor,
    RsxBlendFactor SourceAlphaFactor,
    RsxBlendFactor DestinationAlphaFactor);
