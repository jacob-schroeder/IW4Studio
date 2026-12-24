using System.Text;
using static IW4.Render.Shaders.RsxFragmentLoweringSemantics;
using static IW4.Render.Shaders.RsxShaderComponents;
using static IW4.Render.Shaders.RsxShaderRegisters;

namespace IW4.Render.Shaders;

internal abstract class RsxFragmentInstructionWriter(
    string vectorType,
    string floatSuffix,
    string discardStatement,
    bool skipRedundantHalfWrites,
    bool wgsl = false)
{
    private readonly StringBuilder _body = new();
    private readonly SortedSet<int> _fullRegisters = [];
    private readonly SortedSet<int> _halfRegisters = [];
    private readonly string _zero = $"{vectorType}(0.0{floatSuffix})";

    protected bool Fp32Exports { get; private set; }
    protected bool ExportsDepth { get; private set; }
    protected bool RequiresHalfQuantization { get; private set; }

    protected abstract string FragmentConstant(RsxFragmentInstruction instruction, ISet<string> blockers);
    protected abstract string FragmentInput(RsxFragmentInstruction instruction, ISet<string> blockers);
    protected abstract string? BackendExpression(
        RsxFragmentInstruction instruction,
        bool shadowSampler,
        bool usesThreeCoordinates,
        string s0,
        string s1);

    protected void WriteInstructions(
        IReadOnlyList<RsxFragmentInstruction> instructions,
        RsxFragmentSamplerFeatureProfile samplerProfile,
        RsxFragmentProgramControlFlags? fragmentProgramControl,
        ISet<string> blockers)
    {
        if (fragmentProgramControl is null)
            blockers.Add("fragmentExportBank=unsupported");
        RsxFragmentProgramControlFlags control = fragmentProgramControl.GetValueOrDefault();
        Fp32Exports = (control & RsxFragmentProgramControlFlags.Exports32Bit) != 0;
        ExportsDepth = (control & RsxFragmentProgramControlFlags.DepthExportMask) != 0;
        SortedSet<int> outputs = Fp32Exports ? _fullRegisters : _halfRegisters;
        for (int target = 0; target < 4; target++)
            outputs.Add(ColorExportRegisterIndex(Fp32Exports, target));
        if (ExportsDepth)
            _fullRegisters.Add(1);

        RsxFragmentControlFlowPlan? controlFlow = TryCreateControlFlowPlan(instructions);
        foreach (RsxFragmentInstruction instruction in instructions)
        {
            if (instruction.Offset == controlFlow?.CloseOffset)
                _body.AppendLine("  }");

            if (instruction.IsControlFlow)
            {
                if (controlFlow is { } flow && instruction.Index == flow.InstructionIndex)
                {
                    string condition = FlowCondition(instruction);
                    _body.AppendLine(flow.NegateCondition
                        ? $"  if (!({condition})) {{"
                        : $"  if ({condition}) {{");
                }
                else
                {
                    blockers.Add("fragmentBranchControlFlow=unlowered");
                }
                continue;
            }
            if (instruction.OpcodeType == RsxFragmentOpcode.Kill)
            {
                _body.AppendLine(wgsl
                    ? $"  if ({FlowCondition(instruction)}) {{ {discardStatement} }}"
                    : $"  if ({FlowCondition(instruction)}) {discardStatement}");
                continue;
            }

            AddInstructionBlockers(instruction, blockers);
            if (instruction.OpcodeType == RsxFragmentOpcode.Nop || IsFenceNoOp(instruction))
                continue;

            string? expression = FragmentExpression(instruction, samplerProfile, blockers);
            if (expression is null)
            {
                blockers.Add($"fragmentOpcode0x{instruction.Opcode:X2}=unmapped");
                continue;
            }
            if (!WritesExpression(instruction))
                continue;

            RecordRegisters(instruction);
            expression = ApplyResultModifiers(instruction, expression);
            RequiresHalfQuantization = RequiresHalfQuantization ||
                expression.Contains("rsxFragmentHalf(", StringComparison.Ordinal);
            AppendWrites(instruction, expression);
        }
        if (controlFlow is { } trailing && trailing.CloseOffset == ProgramEndOffset(instructions))
            _body.AppendLine("  }");
    }

    protected void AppendBody(StringBuilder builder)
    {
        AppendRegisterBankDeclaration(builder, vectorType, "R", _fullRegisters, wgsl);
        AppendRegisterBankDeclaration(builder, vectorType, "H", _halfRegisters, wgsl);
        AppendRegisterBankInitialization(builder, "R", _fullRegisters, _zero);
        AppendRegisterBankInitialization(builder, "H", _halfRegisters, _zero);
        builder.AppendLine(wgsl ? $"  var rsxCc0: {vectorType} = {_zero};" : $"  {vectorType} rsxCc0 = {_zero};");
        builder.AppendLine(wgsl ? $"  var rsxCc1: {vectorType} = {_zero};" : $"  {vectorType} rsxCc1 = {_zero};");
        builder.Append(_body);
    }

    private void RecordRegisters(RsxFragmentInstruction instruction)
    {
        if (instruction.OperandCount > 0)
            AddSource(instruction.Source0Operand);
        if (instruction.OperandCount > 1)
            AddSource(instruction.Source1Operand);
        if (instruction.OperandCount > 2)
            AddSource(instruction.Source2Operand);
        if (!instruction.NoDest)
            (instruction.DestFp16 ? _halfRegisters : _fullRegisters).Add(instruction.DestRegister);
    }

    private void AddSource(RsxFragmentOperand operand)
    {
        if (operand.RegisterKind == RsxFragmentRegisterType.Temporary)
            (operand.Fp16 ? _halfRegisters : _fullRegisters).Add(operand.RegisterIndex);
    }

    private string? FragmentExpression(
        RsxFragmentInstruction instruction,
        RsxFragmentSamplerFeatureProfile samplerProfile,
        ISet<string> blockers)
    {
        int count = instruction.OperandCount;
        string s0 = count > 0 ? ReadSource(instruction, instruction.Source0Operand, blockers) : _zero;
        string s1 = count > 1 ? ReadSource(instruction, instruction.Source1Operand, blockers) : _zero;
        string s2 = count > 2 ? ReadSource(instruction, instruction.Source2Operand, blockers) : _zero;
        bool shadowSampler = false;
        bool usesThreeCoordinates = false;
        if (instruction.IsTexture)
        {
            RsxFragmentSamplerFeatures features = samplerProfile.FeaturesFor(instruction.TextureUnit);
            if (!TextureExpressionSupported(instruction, features, blockers))
                return null;
            bool cube = HasFeature(features, RsxFragmentSamplerFeatures.Cube);
            shadowSampler = !cube && HasFeature(features, RsxFragmentSamplerFeatures.Shadow);
            usesThreeCoordinates = cube || HasFeature(features, RsxFragmentSamplerFeatures.Volume);
        }

        return instruction.OpcodeType switch
        {
            RsxFragmentOpcode.Move => s0,
            RsxFragmentOpcode.Multiply => $"({s0} * {s1})",
            RsxFragmentOpcode.Add => $"({s0} + {s1})",
            RsxFragmentOpcode.MultiplyAdd => $"({s0} * {s1} + {s2})",
            RsxFragmentOpcode.Dot2 => $"rsxFragmentSplat(dot(({s0}).xy, ({s1}).xy))",
            RsxFragmentOpcode.Dot3 => $"rsxFragmentSplat(dot(({s0}).xyz, ({s1}).xyz))",
            RsxFragmentOpcode.Dot4 => $"rsxFragmentSplat(dot({s0}, {s1}))",
            RsxFragmentOpcode.Minimum => $"min({s0}, {s1})",
            RsxFragmentOpcode.Maximum => $"max({s0}, {s1})",
            RsxFragmentOpcode.Fraction => $"fract({s0})",
            RsxFragmentOpcode.Floor => $"floor({s0})",
            RsxFragmentOpcode.Reciprocal => $"rsxFragmentSplat(1.0{floatSuffix} / ({s0}).x)",
            RsxFragmentOpcode.ReciprocalSquareRoot => $"rsxFragmentSplat(1.0{floatSuffix} / sqrt(abs(({s0}).x)))",
            RsxFragmentOpcode.ExponentBase2 => $"rsxFragmentSplat(exp2(({s0}).x))",
            RsxFragmentOpcode.LogarithmBase2 => $"rsxFragmentSplat(log2(({s0}).x))",
            RsxFragmentOpcode.SetTrue => $"{vectorType}(1.0{floatSuffix})",
            RsxFragmentOpcode.SetFalse => _zero,
            RsxFragmentOpcode.Cosine => $"rsxFragmentSplat(cos(({s0}).x))",
            RsxFragmentOpcode.Sine => $"rsxFragmentSplat(sin(({s0}).x))",
            RsxFragmentOpcode.Normalize => $"rsxFragmentNormalize(({s0}).xyz)",
            RsxFragmentOpcode.Divide => $"({s0} / ({s1}).x)",
            RsxFragmentOpcode.DivideBySquareRoot => $"rsxFragmentDivideBySqrt({s0}, ({s1}).x)",
            _ => BackendExpression(instruction, shadowSampler, usesThreeCoordinates, s0, s1)
        };
    }

    private string ReadSource(
        RsxFragmentInstruction instruction,
        RsxFragmentOperand operand,
        ISet<string> blockers)
    {
        string value = operand.RegisterKind switch
        {
            RsxFragmentRegisterType.Temporary => $"{(operand.Fp16 ? "H" : "R")}[{operand.RegisterIndex}]",
            RsxFragmentRegisterType.Input => FragmentInput(instruction, blockers),
            RsxFragmentRegisterType.InlineConstant => FragmentConstant(instruction, blockers),
            _ => _zero
        };
        value += $".{Swizzle(operand)}";
        if (operand.Absolute)
            value = $"abs({value})";
        if (!SourcePrecisionIsIgnored(instruction, operand))
        {
            RsxFragmentPrecision precision = instruction.SourcePrecision(operand.SourceIndex);
            if (precision == RsxFragmentPrecision.Half)
            {
                if (operand.RegisterKind != RsxFragmentRegisterType.Temporary || !operand.Fp16)
                    value = $"rsxFragmentHalf({value})";
            }
            else if (precision == RsxFragmentPrecision.Saturate)
            {
                value = Saturate(value);
            }
            else
            {
                value = ClampFixed(value, precision);
            }
        }
        return operand.Negate ? $"(-{value})" : value;
    }

    private string ApplyResultModifiers(RsxFragmentInstruction instruction, string expression)
    {
        if (ScaleFactor(instruction.Scale) is { } scale)
            expression = $"({expression} * {scale}{floatSuffix})";
        if (instruction.NoDest)
            return expression;

        // Later instructions observe the FP16 storage boundary before the clamp.
        if (instruction.DestFp16 && (!skipRedundantHalfWrites || !ResultIsAlreadyHalf(instruction)))
            expression = $"rsxFragmentHalf({expression})";
        if (instruction.Saturate)
            return Saturate(expression);
        return DestinationPrecisionIsIgnored(instruction)
            ? expression
            : ClampFixed(expression, instruction.DestinationPrecision);
    }

    private string Saturate(string value) =>
        $"rsxFragmentPrecisionClamp({value}, 0.0{floatSuffix}, 1.0{floatSuffix})";

    private string ClampFixed(string value, RsxFragmentPrecision precision) => precision switch
    {
        RsxFragmentPrecision.Fixed12 => $"rsxFragmentPrecisionClamp({value}, -2.0{floatSuffix}, 2.0{floatSuffix})",
        RsxFragmentPrecision.Fixed9 => $"rsxFragmentPrecisionClamp({value}, -1.0{floatSuffix}, 1.0{floatSuffix})",
        _ => value
    };

    private void AppendWrites(RsxFragmentInstruction instruction, string expression)
    {
        bool unconditional = instruction.ConditionTest == RsxConditionTest.True;
        string mask = WriteMask(instruction.WriteMask);
        string conditionRegister = instruction.ConditionWriteRegister1 ? "rsxCc1" : "rsxCc0";
        string value = $"rsxCcValue{instruction.Index}";
        if (instruction.NoDest)
        {
            _body.AppendLine(wgsl ? $"  let {value}: {vectorType} = {expression};" : $"  {vectorType} {value} = {expression};");
            if (wgsl)
            {
                AppendComponentWrites(instruction, conditionRegister, value, unconditional);
            }
            else
            {
                _body.AppendLine(unconditional
                    ? $"  {conditionRegister}.{mask} = {value}.{mask};"
                    : $"  if ({FlowCondition(instruction)}) {conditionRegister}.{mask} = {value}.{mask};");
            }
            return;
        }

        string destination = $"{(instruction.DestFp16 ? "H" : "R")}[{instruction.DestRegister}]";
        if (unconditional && !instruction.CondWriteEnabled && (!wgsl || instruction.WriteMask == RsxFragmentWriteMask.All))
        {
            _body.AppendLine(wgsl
                ? $"  {destination} = {expression};"
                : $"  {destination}.{mask} = ({expression}).{mask};");
            return;
        }

        _body.AppendLine(wgsl ? $"  let {value}: {vectorType} = {expression};" : $"  {vectorType} {value} = {expression};");
        AppendComponentWrites(instruction, destination, value, unconditional);
        if (instruction.CondWriteEnabled)
        {
            if (wgsl)
                AppendComponentWrites(instruction, conditionRegister, destination, true);
            else
                _body.AppendLine($"  {conditionRegister}.{mask} = {destination}.{mask};");
        }
    }

    private void AppendComponentWrites(RsxFragmentInstruction instruction, string destination, string value, bool unconditional)
    {
        for (int component = 0; component < 4; component++)
        {
            if ((instruction.WriteMask & (RsxFragmentWriteMask)(1 << component)) == 0)
                continue;
            char channel = SwizzleChar((RsxSwizzleComponent)component);
            string assignment = $"{destination}.{channel} = {value}.{channel};";
            _body.AppendLine(unconditional
                ? $"  {assignment}"
                : wgsl
                    ? $"  if ({ComponentCondition(instruction, component)}) {{ {assignment} }}"
                    : $"  if ({ComponentCondition(instruction, component)}) {assignment}");
        }
    }

    private static string ComponentCondition(RsxFragmentInstruction instruction, int component)
    {
        string register = instruction.ConditionReadRegister1 ? "rsxCc1" : "rsxCc0";
        char channel = SwizzleChar(instruction.ConditionSwizzle(component));
        string test = ConditionTestName(instruction.ConditionTest);
        return $"rsxFragmentCcTest{test}({register}.{channel})";
    }

    private static string FlowCondition(RsxFragmentInstruction instruction) =>
        string.Join(" || ", Enumerable.Range(0, 4).Select(component => ComponentCondition(instruction, component)));
}
