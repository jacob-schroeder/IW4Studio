using IW4.Render.Execution;
using IW4.Render.Techniques;

namespace IW4.Render.UI;

public sealed class UiMaterialCpuPreviewPlan
{
    private readonly UiMaterialExecutionDiagnostic[] _diagnostics;

    private UiMaterialCpuPreviewPlan(
        UiMaterialCpuPreviewCompositeState? compositeState,
        IEnumerable<UiMaterialExecutionDiagnostic> diagnostics)
    {
        CompositeState = compositeState;
        _diagnostics = diagnostics.ToArray();
        if (_diagnostics.Any(diagnostic => diagnostic is null))
        {
            throw new ArgumentException(
                "A CPU preview plan cannot contain null diagnostics.",
                nameof(diagnostics));
        }

        bool blocked = _diagnostics.Any(diagnostic =>
            diagnostic.Severity ==
            UiDiagnosticSeverity.Blocker);
        if ((compositeState is null) != blocked)
        {
            throw new ArgumentException(
                "A CPU preview state is available exactly when its plan " +
                "contains no blockers.",
                nameof(diagnostics));
        }

        Diagnostics = Array.AsReadOnly(_diagnostics);
    }

    public UiMaterialCpuPreviewCompositeState? CompositeState { get; }

    public IReadOnlyList<UiMaterialExecutionDiagnostic> Diagnostics { get; }

    public static UiMaterialCpuPreviewPlan Blocked(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new UiMaterialCpuPreviewPlan(
            null,
            [new UiMaterialExecutionDiagnostic(
                UiMaterialExecutionDiagnosticCode
                    .UnsupportedCpuPreviewCompositeState,
                UiDiagnosticSeverity.Blocker,
                message)]);
    }

    public static UiMaterialCpuPreviewPlan Plan(RenderState state)
    {
        var diagnostics = new List<UiMaterialExecutionDiagnostic>();
        if (!state.HasState)
            Block(diagnostics, "The selected material pass has no decoded PS3 state.");
        if (state.ShaderPackerSrgbEnabled)
        {
            Block(
                diagnostics,
                "The selected material enables PS3 shader-packer sRGB output.");
        }
        if (state.StencilEnabled)
        {
            Block(
                diagnostics,
                "The selected material enables stencil testing or writes; " +
                "the Menu preview does not emulate stencil behavior.");
        }
        if (state.DepthTestEnabled || state.DepthWriteEnabled)
        {
            Block(
                diagnostics,
                "The selected material owns depth state, which a 2D Menu " +
                "preview cannot reproduce.");
        }
        if (state.PolygonOffsetMode == RenderPolygonOffsetMode.Explicit)
        {
            Block(
                diagnostics,
                "The selected material enables polygon offset, which is not " +
                "meaningful for the Menu CPU compositor.");
        }
        CullMode? cullMode = Cull.Resolve(state);
        if (cullMode is null)
        {
            Block(
                diagnostics,
                "The selected material has an unsupported cull tuple " +
                $"{state.CullEnabled}/0x{(uint)state.CullFace:X4}.");
        }
        if (state.PolygonMode != RsxPolygonMode.Fill)
        {
            Block(
                diagnostics,
                "The selected material does not use filled polygons.");
        }

        bool validMask = state.ColorMask is RsxColorMask.Rgb or RsxColorMask.Alpha or RsxColorMask.Rgba;
        if (!validMask)
        {
            Block(
                diagnostics,
                $"Primary color mask 0x{(uint)state.ColorMask:X8} is not one of " +
                "the decoded PS3 RGB-only, alpha-only, or RGBA write masks.");
        }

        AlphaTestMode? alphaTest = AlphaTest.Resolve(state);
        if (alphaTest is null)
        {
            Block(
                diagnostics,
                "The selected material has an unsupported alpha-test tuple " +
                $"0x{(uint)state.AlphaFunc:X4}/0x{state.AlphaRef:X2}.");
        }

        RenderState blendState = state.BlendEnabled ? state : RenderState.Default;
        var blend = new UiMaterialCpuPreviewBlendState(
            blendState.BlendEnabled, blendState.BlendEquationRgb, blendState.BlendEquationAlpha,
            blendState.BlendSourceRgb, blendState.BlendDestinationRgb,
            blendState.BlendSourceAlpha, blendState.BlendDestinationAlpha);
        if (!RenderStateExecutionCapability.SupportsBlend(state))
        {
            Block(
                diagnostics,
                "The selected material has an unsupported PS3 blend tuple " +
                $"(rgb 0x{(uint)state.BlendEquationRgb:X4}/" +
                $"0x{(uint)state.BlendSourceRgb:X4}/" +
                $"0x{(uint)state.BlendDestinationRgb:X4}, alpha " +
                $"0x{(uint)state.BlendEquationAlpha:X4}/" +
                $"0x{(uint)state.BlendSourceAlpha:X4}/" +
                $"0x{(uint)state.BlendDestinationAlpha:X4}).");
        }
        else if (validMask && (state.ColorMask & RsxColorMask.Rgb) != 0 &&
                 !CanCompositeRgbOverOpaqueStage(blend))
        {
            Block(
                diagnostics,
                "The selected RGB blend tuple depends on the existing color " +
                "target in a way that cannot be represented by an Avalonia " +
                "overlay. The Menu preview will not substitute source-over " +
                "blending for it.");
        }

        if (alphaTest is null || cullMode is null ||
            diagnostics.Any(diagnostic => diagnostic.Severity == UiDiagnosticSeverity.Blocker))
            return new UiMaterialCpuPreviewPlan(null, diagnostics);

        return new UiMaterialCpuPreviewPlan(
            new UiMaterialCpuPreviewCompositeState(state.ColorMask, alphaTest.Value, cullMode.Value, blend),
            diagnostics);
    }

    /// <summary>
    /// Returns whether an RGB blend can be represented by the CPU overlay on
    /// an opaque Menu target. Its factor pair must preserve a valid overlay
    /// coverage value; arbitrary scalar additive pairs can exceed it.
    /// </summary>
    public static bool CanCompositeRgbOverOpaqueStage(
        UiMaterialCpuPreviewBlendState blend)
    {
        if (!blend.IsEnabled)
            return true;
        if (blend.RgbEquation != RsxBlendEquation.Add)
            return false;

        // RGB factors must stay scalar. The compositor keeps an Avalonia
        // overlay rather than a native color target, so SRC_COLOR and
        // DST_COLOR cannot be collapsed to an alpha value. Further, the
        // source/destination pair must either replace/attenuate one side or
        // be complementary; otherwise its result cannot be encoded as a
        // source-over overlay with coverage in [0, 1].
        if (blend.SourceRgbFactor == RsxBlendFactor.Zero)
            return IsScalarBlendFactor(blend.DestinationRgbFactor);
        if (blend.DestinationRgbFactor == RsxBlendFactor.Zero)
            return IsScalarBlendFactor(blend.SourceRgbFactor);

        return (blend.SourceRgbFactor, blend.DestinationRgbFactor) switch
        {
            (RsxBlendFactor.SourceAlpha,
                RsxBlendFactor.OneMinusSourceAlpha) => true,
            (RsxBlendFactor.OneMinusSourceAlpha,
                RsxBlendFactor.SourceAlpha) => true,
            (RsxBlendFactor.DestinationAlpha,
                RsxBlendFactor.OneMinusDestinationAlpha) => true,
            (RsxBlendFactor.OneMinusDestinationAlpha,
                RsxBlendFactor.DestinationAlpha) => true,
            _ => false
        };
    }

    private static bool IsScalarBlendFactor(
        RsxBlendFactor factor) =>
        factor is RsxBlendFactor.Zero or
                  RsxBlendFactor.One or
                  RsxBlendFactor.SourceAlpha or
                  RsxBlendFactor.OneMinusSourceAlpha or
                  RsxBlendFactor.DestinationAlpha or
                  RsxBlendFactor.OneMinusDestinationAlpha;

    private static void Block(
        ICollection<UiMaterialExecutionDiagnostic> diagnostics,
        string message) =>
        diagnostics.Add(new UiMaterialExecutionDiagnostic(
            UiMaterialExecutionDiagnosticCode
                .UnsupportedCpuPreviewCompositeState,
            UiDiagnosticSeverity.Blocker,
            message));
}
