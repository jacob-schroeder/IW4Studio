using IW4.Render.Techniques;
using Silk.NET.WebGPU;
using RsxCullMode = IW4.Render.Techniques.CullMode;
using RsxStencilFaceState = IW4.Render.Techniques.StencilFaceState;
using WgpuCullMode = Silk.NET.WebGPU.CullMode;
using WgpuColorWriteMask = Silk.NET.WebGPU.ColorWriteMask;
using WgpuStencilFaceState = Silk.NET.WebGPU.StencilFaceState;

namespace IW4.Render.WebGpu.Graphics;

internal static class GpuRenderState
{
    internal static WgpuCullMode CullMode(RenderState authoredState)
    {
        RenderState state = Effective(authoredState);
        return Cull.Resolve(state) switch
        {
            RsxCullMode.Disabled => WgpuCullMode.None,
            RsxCullMode.Front => WgpuCullMode.Front,
            RsxCullMode.Back => WgpuCullMode.Back,
            _ => throw new InvalidOperationException("The authored cull tuple is not executable.")
        };
    }

    internal static DepthStencilState Depth(RenderState authoredState)
    {
        RenderState state = Effective(authoredState);
        if (state.PolygonOffsetMode == RenderPolygonOffsetMode.Inherit)
            throw new InvalidOperationException("Resolve inherited polygon offset before creating a WebGPU pipeline.");
        if (state.Stencil.Enabled && state.Stencil.Front.CompareMask != state.Stencil.Back.CompareMask)
            throw new InvalidOperationException("WebGPU cannot use different front and back stencil read masks.");

        var depth = new DepthStencilState
        {
            Format = GpuPipeline.DepthFormat,
            DepthWriteEnabled = state.DepthWriteEnabled,
            DepthCompare = state.DepthTestEnabled ? Compare(state.DepthFunc) : CompareFunction.Always,
            StencilFront = state.Stencil.Enabled ? Stencil(state.Stencil.Front) : KeepStencil(),
            StencilBack = state.Stencil.Enabled ? Stencil(state.Stencil.Back) : KeepStencil(),
            StencilReadMask = state.Stencil.Enabled ? state.Stencil.Front.CompareMask : byte.MaxValue,
            StencilWriteMask = state.Stencil.Enabled ? byte.MaxValue : 0u
        };
        if (state.PolygonOffsetMode == RenderPolygonOffsetMode.Explicit)
        {
            depth.DepthBias = checked((int)state.PolygonOffsetUnits);
            depth.DepthBiasSlopeScale = state.PolygonOffsetFactor;
        }
        return depth;
    }

    internal static BlendState Blend(RenderState authoredState)
    {
        RenderState state = Effective(authoredState);
        return new BlendState
        {
            Color = BlendPart(state.BlendEquationRgb, state.BlendSourceRgb, state.BlendDestinationRgb),
            Alpha = BlendPart(state.BlendEquationAlpha, state.BlendSourceAlpha, state.BlendDestinationAlpha)
        };
    }

    internal static WgpuColorWriteMask ColorMask(RenderState authoredState)
    {
        RenderState state = Effective(authoredState);
        WgpuColorWriteMask result = WgpuColorWriteMask.None;
        if ((state.ColorMask & RsxColorMask.Red) != 0) result |= WgpuColorWriteMask.Red;
        if ((state.ColorMask & RsxColorMask.Green) != 0) result |= WgpuColorWriteMask.Green;
        if ((state.ColorMask & RsxColorMask.Blue) != 0) result |= WgpuColorWriteMask.Blue;
        if ((state.ColorMask & RsxColorMask.Alpha) != 0) result |= WgpuColorWriteMask.Alpha;
        return result;
    }

    private static RenderState Effective(RenderState state) =>
        state.HasState ? state : RenderState.Default;

    private static WgpuStencilFaceState KeepStencil() => new()
    {
        Compare = CompareFunction.Always,
        FailOp = StencilOperation.Keep,
        DepthFailOp = StencilOperation.Keep,
        PassOp = StencilOperation.Keep
    };

    private static WgpuStencilFaceState Stencil(RsxStencilFaceState state) => new()
    {
        Compare = Compare(state.Function),
        FailOp = StencilOperationFor(state.FailOperation),
        DepthFailOp = StencilOperationFor(state.DepthFailOperation),
        PassOp = StencilOperationFor(state.PassOperation)
    };

    private static CompareFunction Compare(RsxCompareFunction value) => value switch
    {
        RsxCompareFunction.Never => CompareFunction.Never,
        RsxCompareFunction.Less => CompareFunction.Less,
        RsxCompareFunction.Equal => CompareFunction.Equal,
        RsxCompareFunction.LessThanOrEqual => CompareFunction.LessEqual,
        RsxCompareFunction.Greater => CompareFunction.Greater,
        RsxCompareFunction.NotEqual => CompareFunction.NotEqual,
        RsxCompareFunction.GreaterThanOrEqual => CompareFunction.GreaterEqual,
        RsxCompareFunction.Always => CompareFunction.Always,
        _ => throw new InvalidOperationException($"Unsupported RSX comparison function 0x{(uint)value:X4}.")
    };

    private static StencilOperation StencilOperationFor(RsxStencilOperation value) => value switch
    {
        RsxStencilOperation.Zero => StencilOperation.Zero,
        RsxStencilOperation.Invert => StencilOperation.Invert,
        RsxStencilOperation.Keep => StencilOperation.Keep,
        RsxStencilOperation.Replace => StencilOperation.Replace,
        RsxStencilOperation.IncrementSaturate => StencilOperation.IncrementClamp,
        RsxStencilOperation.DecrementSaturate => StencilOperation.DecrementClamp,
        RsxStencilOperation.IncrementWrap => StencilOperation.IncrementWrap,
        RsxStencilOperation.DecrementWrap => StencilOperation.DecrementWrap,
        _ => throw new InvalidOperationException($"Unsupported RSX stencil operation 0x{(uint)value:X4}.")
    };

    private static BlendComponent BlendPart(
        RsxBlendEquation equation, RsxBlendFactor source, RsxBlendFactor destination)
    {
        BlendOperation operation = equation switch
        {
            RsxBlendEquation.Add => BlendOperation.Add,
            RsxBlendEquation.Subtract => BlendOperation.Subtract,
            RsxBlendEquation.ReverseSubtract => BlendOperation.ReverseSubtract,
            RsxBlendEquation.Minimum => BlendOperation.Min,
            RsxBlendEquation.Maximum => BlendOperation.Max,
            _ => throw new InvalidOperationException($"Unsupported RSX blend equation 0x{(uint)equation:X4}.")
        };
        // WebGPU requires unity factors for minimum and maximum operations.
        bool extremum = operation is BlendOperation.Min or BlendOperation.Max;
        return new BlendComponent
        {
            Operation = operation,
            SrcFactor = extremum ? BlendFactor.One : BlendFactorFor(source),
            DstFactor = extremum ? BlendFactor.One : BlendFactorFor(destination)
        };
    }

    private static BlendFactor BlendFactorFor(RsxBlendFactor value) => value switch
    {
        RsxBlendFactor.Zero => BlendFactor.Zero,
        RsxBlendFactor.One => BlendFactor.One,
        RsxBlendFactor.SourceColor => BlendFactor.Src,
        RsxBlendFactor.OneMinusSourceColor => BlendFactor.OneMinusSrc,
        RsxBlendFactor.SourceAlpha => BlendFactor.SrcAlpha,
        RsxBlendFactor.OneMinusSourceAlpha => BlendFactor.OneMinusSrcAlpha,
        RsxBlendFactor.DestinationColor => BlendFactor.Dst,
        RsxBlendFactor.OneMinusDestinationColor => BlendFactor.OneMinusDst,
        RsxBlendFactor.DestinationAlpha => BlendFactor.DstAlpha,
        RsxBlendFactor.OneMinusDestinationAlpha => BlendFactor.OneMinusDstAlpha,
        _ => throw new InvalidOperationException($"Unsupported RSX blend factor 0x{(uint)value:X4}.")
    };
}
