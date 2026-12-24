using System.Collections.Immutable;
using System.Text;
using IW4.Render.Shaders;
using IW4.Render.Techniques;
using static IW4.Render.Shaders.RsxFragmentLoweringSemantics;

namespace IW4.Render.WebGpu.Shaders;

internal sealed class RsxFragmentWgslLowerer()
    : RsxFragmentInstructionWriter("vec4f", "", "rsxKilled = true;", skipRedundantHalfWrites: false, wgsl: true)
{
    private IReadOnlyDictionary<int, string> _codeConstants = new Dictionary<int, string>();
    private bool _hasControlFlow;
    private int? _processedFloatZDestination;

    internal static RsxShaderLoweringResult Lower(
        RsxFragmentProgramIr program,
        RenderState state,
        IReadOnlyDictionary<int, string> codeConstants,
        RsxFrameSamplers frame)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(codeConstants);

        var blockers = new SortedSet<string>(StringComparer.Ordinal);
        AddProgramBlockers(program, blockers);
        if (frame.ProcessedFloatZ is { } depthUnit &&
            (!program.SamplerUses.Any(use => use.Destination == depthUnit) ||
             program.SamplerUses.Any(use => use.Destination == depthUnit &&
                 use.Opcode is not RsxFragmentOpcode.Texture and not RsxFragmentOpcode.TextureProjective)))
            blockers.Add("fragmentProcessedFloatZOpcode=unsupported");
        // Predicates mask the destination write, not the sample. Keep implicit
        // derivatives for those programs and defer KIL until all reads finish.
        bool kill = program.Instructions.Any(instruction => instruction.OpcodeType == RsxFragmentOpcode.Kill);
        bool divergentFlow = program.Instructions.Any(instruction => instruction.IsControlFlow);
        if (divergentFlow && program.Instructions.Any(instruction =>
            instruction.OpcodeType is RsxFragmentOpcode.DerivativeX or RsxFragmentOpcode.DerivativeY))
            blockers.Add("fragmentDerivativeControlFlow=unsupported");
        AlphaTestMode? alphaTest = AlphaTest.Resolve(state);
        if (alphaTest is null)
            blockers.Add("fragmentAlphaTest=unsupported");
        if (program.Instructions.IsEmpty)
            return new RsxShaderLoweringResult(null, blockers.ToImmutableArray());

        var writer = new RsxFragmentWgslLowerer
        {
            _codeConstants = codeConstants,
            _hasControlFlow = divergentFlow,
            _processedFloatZDestination = frame.ProcessedFloatZ
        };
        writer.WriteInstructions(program.Instructions, program.SamplerFeatureProfile,
            program.ProgramControl.IsValid ? program.ProgramControl.EmittedFlags : null, blockers);

        var source = new StringBuilder();
        // Keep the frame textures in binding order. On Metal the opposite
        // order made distortion shaders read post-sun color as scene depth.
        if (frame.ProcessedFloatZ.HasValue)
            AppendProcessedFloatZ(source);
        AppendSamplerDeclarations(source, program, blockers, frame);
        AppendHelpers(source, writer.RequiresHalfQuantization);
        if (writer.ExportsDepth)
            source.AppendLine("struct RsxOutput { @location(0) color: vec4f, @builtin(frag_depth) depth: f32 }");
        string output = writer.ExportsDepth ? "RsxOutput" : "@location(0) vec4f";
        source.AppendLine($"@fragment fn rsxFragment(rsxIn: RsxVaryings, @builtin(front_facing) rsxFrontFacing: bool) -> {output} {{");
        if (kill)
            source.AppendLine("  var rsxKilled = false;");
        writer.AppendBody(source);
        if (kill)
            source.AppendLine("  if (rsxKilled) { discard; }");
        source.AppendLine($"  var rsxColorExport0 = {ColorExportRegisterName(writer.Fp32Exports, 0)};");
        if (!state.BlendEnabled)
        {
            source.AppendLine("  if (frame.fxPositions[0].w > 0.0 && dot(rsxIn.fxNormal, rsxIn.fxNormal) > 0.0) {");
            source.AppendLine("    let radiance = fxIrradiance(rsxIn.fxPosition, normalize(rsxIn.fxNormal));");
            source.AppendLine("    rsxColorExport0 = vec4f(rsxColorExport0.rgb * (1.0 + radiance), rsxColorExport0.a);");
            source.AppendLine("  }");
        }
        AppendFixedFunction(source, state, program.ProgramControl.EmittedControl, alphaTest);
        source.AppendLine(writer.ExportsDepth
            ? "  return RsxOutput(rsxColorExport0, saturate(R[1].z));"
            : "  return rsxColorExport0;");
        source.AppendLine("}");
        return new RsxShaderLoweringResult(source.ToString(), blockers.ToImmutableArray());
    }

    private static void AppendSamplerDeclarations(
        StringBuilder source, RsxFragmentProgramIr program, ISet<string> blockers,
        RsxFrameSamplers frame)
    {
        foreach (int unit in program.SamplerUses.Select(use => use.Destination).Distinct().Order())
        {
            if (unit == frame.ProcessedFloatZ)
                continue;
            if (unit is < 0 or > 15)
            {
                blockers.Add($"fragmentSamplerDest{unit}=unsupported");
                continue;
            }
            RsxFragmentSamplerFeatures features = program.SamplerFeatureProfile.FeaturesFor(unit);
            bool shadow = HasFeature(features, RsxFragmentSamplerFeatures.Shadow);
            string type = shadow ? "texture_depth_2d" :
                HasFeature(features, RsxFragmentSamplerFeatures.Cube) ? "texture_cube<f32>" :
                HasFeature(features, RsxFragmentSamplerFeatures.Volume) ? "texture_3d<f32>" :
                "texture_2d<f32>";
            bool postSun = unit == frame.ResolvedPostSun;
            int group = postSun ? 0 : 1;
            int binding = postSun ? 2 : unit * 2;
            source.AppendLine($"@group({group}) @binding({binding}) var rsxTexture{unit}: {type};");
            source.AppendLine($"@group({group}) @binding({binding + 1}) var rsxSampler{unit}: {(shadow ? "sampler_comparison" : "sampler")};");
        }
    }

    private static void AppendProcessedFloatZ(StringBuilder source)
    {
        source.AppendLine("@group(0) @binding(1) var sceneDepth: texture_depth_multisampled_2d;");
        source.AppendLine("fn rsxProcessedFloatZ(uv: vec2f) -> f32 {");
        source.AppendLine("  let size = vec2f(textureDimensions(sceneDepth));");
        source.AppendLine("  let nativePixel = floor(uv * frame.depthProjection.zw);");
        source.AppendLine("  let pixel = clamp(vec2i(floor((nativePixel + 0.5) * size / frame.depthProjection.zw)), vec2i(0), vec2i(textureDimensions(sceneDepth)) - vec2i(1));");
        source.AppendLine("  let depth = depth24(textureLoad(sceneDepth, pixel, 0));");
        source.AppendLine("  let distance = frame.depthProjection.y / (depth + frame.depthProjection.x);");
        source.AppendLine("  let floatZ = frame.zNear.x / max(distance, 1e-8);");
        source.AppendLine("  if (floatZ < 0.984375) { return frame.zNear.x / max(floatZ, 1e-8); }");
        source.AppendLine("  return -0.0015621185 / max(floatZ - 0.984375, 1e-8);");
        source.AppendLine("}");
    }

    private static void AppendHelpers(StringBuilder source, bool half)
    {
        source.AppendLine("fn rsxFragmentSplat(v: f32) -> vec4f { return vec4f(v); }");
        source.AppendLine("fn rsxFragmentNormalize(v: vec3f) -> vec4f { let n = select(v, normalize(v), length(v) > 0.0); return n.xyzz; }");
        source.AppendLine("fn rsxFragmentDivideBySqrt(a: vec4f, b: f32) -> vec4f { let q = a / sqrt(abs(b)); return select(a, q, abs(a) > vec4f(0.0)); }");
        source.AppendLine("fn rsxFragmentBool4(v: vec4<bool>) -> vec4f { return select(vec4f(0.0), vec4f(1.0), v); }");
        source.AppendLine("fn rsxFragmentPrecisionClamp(value: vec4f, minimum: f32, maximum: f32) -> vec4f { return clamp(select(value, vec4f(0.0), value != value), vec4f(minimum), vec4f(maximum)); }");
        if (half)
            source.AppendLine("fn rsxFragmentHalf(value: vec4f) -> vec4f { return vec4f(unpack2x16float(pack2x16float(value.xy)), unpack2x16float(pack2x16float(value.zw))); }");
        RsxShaderComponents.AppendWgslConditionFunctions(source, "rsxFragmentCcTest");
    }

    private static void AppendFixedFunction(StringBuilder source, RenderState state, uint control, AlphaTestMode? alphaTest)
    {
        string? condition = alphaTest switch
        {
            AlphaTestMode.GreaterZero => "rsxColorExport0.a > 0.0",
            AlphaTestMode.Less128 => "rsxColorExport0.a < (128.0 / 255.0)",
            AlphaTestMode.GreaterEqual128 => "rsxColorExport0.a >= (128.0 / 255.0)",
            _ => null
        };
        if (condition is not null)
            source.AppendLine($"  if (!({condition})) {{ discard; }}");

        RsxShaderPackerMode packer = RsxShaderPacker.Resolve(control, state, false);
        if (!RsxShaderPacker.ConvertsToSrgb(packer))
            return;
        if (packer == RsxShaderPackerMode.PremultipliedLinearToSrgbProgramEpilogue)
        {
            source.AppendLine("  if (rsxColorExport0.a > 0.0) {");
            source.AppendLine("    rsxColorExport0 = vec4f(packSrgb(max(rsxColorExport0.rgb / rsxColorExport0.a, vec3f(0.0))) * rsxColorExport0.a, rsxColorExport0.a);");
            source.AppendLine("  } else { rsxColorExport0 = vec4f(0.0, 0.0, 0.0, rsxColorExport0.a); }");
        }
        else
            source.AppendLine("  rsxColorExport0 = vec4f(packSrgb(rsxColorExport0.rgb), rsxColorExport0.a);");
    }

    protected override string FragmentConstant(RsxFragmentInstruction instruction, ISet<string> blockers)
    {
        if (instruction.StaticPixelConstantArgumentOrdinal is { } ordinal)
        {
            if (ordinal is < 0 or >= 64)
                blockers.Add("fragmentStaticPixelConstantIndex=invalid");
            return ordinal is < 0 or >= 64 ? "vec4f(0.0)" : $"material.pixel[{ordinal}]";
        }
        if (instruction.DirectCodeConstantIndex is { } index)
        {
            if (_codeConstants.TryGetValue(index, out string? value) && !string.IsNullOrWhiteSpace(value))
                return value;
            blockers.Add($"fragmentCodePixelConstant{index}=unmapped");
            return "vec4f(0.0)";
        }
        return instruction.Constant is { } constant
            ? $"vec4f(bitcast<f32>(0x{constant.XBits:X8}u), bitcast<f32>(0x{constant.YBits:X8}u), bitcast<f32>(0x{constant.ZBits:X8}u), bitcast<f32>(0x{constant.WBits:X8}u))"
            : "vec4f(0.0)";
    }

    protected override string FragmentInput(RsxFragmentInstruction instruction, ISet<string> blockers)
    {
        RsxFragmentInputAttribute input = instruction.SourceAttribute;
        return input switch
        {
            RsxFragmentInputAttribute.WindowPosition => "rsxIn.position",
            RsxFragmentInputAttribute.Color0 => "clamp(rsxIn.color0, vec4f(0.0), vec4f(1.0))",
            RsxFragmentInputAttribute.Color1 => "clamp(rsxIn.color1, vec4f(0.0), vec4f(1.0))",
            >= RsxFragmentInputAttribute.TextureCoordinate0 and <= RsxFragmentInputAttribute.TextureCoordinate7 =>
                TextureCoordinate(input, instruction.PerspectiveCorrection),
            RsxFragmentInputAttribute.SignedSideArea => "vec4f(select(-1.0, 1.0, rsxFrontFacing))",
            _ => UnsupportedInput(input, blockers)
        };
    }

    private static string TextureCoordinate(RsxFragmentInputAttribute input, bool perspective)
    {
        string value = $"rsxIn.texcoord{(int)input - (int)RsxFragmentInputAttribute.TextureCoordinate0}";
        return perspective ? $"({value} * rsxIn.position.w)" : value;
    }

    private static string UnsupportedInput(RsxFragmentInputAttribute input, ISet<string> blockers)
    {
        AddUnsupportedInputBlocker(input, blockers);
        return "vec4f(0.0)";
    }

    protected override string? BackendExpression(RsxFragmentInstruction instruction, bool shadowSampler,
        bool usesThreeCoordinates, string s0, string s1)
    {
        int unit = instruction.TextureUnit;
        string coordinates = $"({s0}).{(usesThreeCoordinates ? "xyz" : "xy")}";
        string bias = $"material.bias[{unit / 4}][{unit % 4}]";
        if (unit == _processedFloatZDestination && instruction.IsTexture)
        {
            string uv = instruction.OpcodeType == RsxFragmentOpcode.TextureProjective
                ? $"({s0}).xy / ({s0}).w" : $"({s0}).xy";
            return $"rsxFragmentSplat(rsxProcessedFloatZ({uv}))";
        }
        return instruction.OpcodeType switch
        {
            // At normal incidence the half-precision Fresnel base 1 - abs(N.V) can
            // round to zero or below. Keep LG2 finite using the smallest normal f32.
            RsxFragmentOpcode.LogarithmBase2 => $"rsxFragmentSplat(log2(max(({s0}).x, 0x1p-126f)))",
            RsxFragmentOpcode.SetLessThan => $"rsxFragmentBool4({s0} < {s1})",
            RsxFragmentOpcode.SetGreaterThanOrEqual => $"rsxFragmentBool4({s0} >= {s1})",
            RsxFragmentOpcode.SetLessThanOrEqual => $"rsxFragmentBool4({s0} <= {s1})",
            RsxFragmentOpcode.SetGreaterThan => $"rsxFragmentBool4({s0} > {s1})",
            RsxFragmentOpcode.SetNotEqual => $"rsxFragmentBool4({s0} != {s1})",
            RsxFragmentOpcode.SetEqual => $"rsxFragmentBool4({s0} == {s1})",
            RsxFragmentOpcode.DerivativeX => $"dpdx({s0})",
            RsxFragmentOpcode.DerivativeY => $"dpdy({s0})",
            RsxFragmentOpcode.Texture when shadowSampler => Shadow(unit, s0, projective: false),
            RsxFragmentOpcode.TextureProjective when shadowSampler => Shadow(unit, s0, projective: true),
            RsxFragmentOpcode.Texture => Sample(unit, coordinates, bias, explicitLevel: _hasControlFlow),
            RsxFragmentOpcode.TextureProjective => Sample(unit, $"({s0}).xy / ({s0}).w", bias, explicitLevel: _hasControlFlow),
            RsxFragmentOpcode.TextureLod => Sample(unit, coordinates, $"({s1}).x", explicitLevel: true),
            RsxFragmentOpcode.TextureBias => Sample(unit, coordinates, $"({s1}).x + {bias}", explicitLevel: _hasControlFlow),
            _ => null
        };
    }

    private static string Sample(int unit, string coordinates, string level, bool explicitLevel) =>
        $"remap({(explicitLevel ? "textureSampleLevel" : "textureSampleBias")}(rsxTexture{unit}, rsxSampler{unit}, {coordinates}, {level}), material.swizzle[{unit}])";

    private static string Shadow(int unit, string source, bool projective)
    {
        string coordinate = projective ? $"({source}).xy / ({source}).w" : $"({source}).xy";
        string reference = projective ? $"({source}).z / ({source}).w" : $"({source}).z";
        string uv = $"rsxShadowUv({unit}u, {coordinate}, vec2f(textureDimensions(rsxTexture{unit})))";
        return $"rsxFragmentSplat(textureSampleCompareLevel(rsxTexture{unit}, rsxSampler{unit}, {uv}, {reference}))";
    }
}
