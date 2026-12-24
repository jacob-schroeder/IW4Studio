using System.Text;
using static IW4.Render.Shaders.RsxShaderRegisters;

namespace IW4.Render.Shaders;

internal abstract class RsxVertexInstructionWriter(string vectorType, string boolVectorType, string floatSuffix, bool wgsl = false)
{
    private readonly StringBuilder _body = new();
    protected SortedSet<int> InputRegisters { get; } = [];
    private SortedSet<int> TempRegisters { get; } = [];

    // Fixed exports include clip position, front colors and the eight texture coordinates.
    private SortedSet<int> OutputRegisters { get; } =
    [
        (byte)RsxVertexResult.Position,
        (byte)RsxVertexResult.FrontColor0,
        (byte)RsxVertexResult.FrontColor1,
        (byte)RsxVertexResult.TextureCoordinate0,
        (byte)RsxVertexResult.TextureCoordinate1,
        (byte)RsxVertexResult.TextureCoordinate2,
        (byte)RsxVertexResult.TextureCoordinate3,
        (byte)RsxVertexResult.TextureCoordinate4,
        (byte)RsxVertexResult.TextureCoordinate5,
        (byte)RsxVertexResult.TextureCoordinate6,
        (byte)RsxVertexResult.TextureCoordinate7
    ];

    protected bool UsesConditionCodes { get; private set; }

    private readonly string _zero = $"{vectorType}(0.0{floatSuffix})";
    private readonly string _one = $"{vectorType}(1.0{floatSuffix})";

    protected abstract string ConstantSource(int destination);
    protected abstract string? ComparisonExpression(RsxVertexVectorOpcode opcode, string s0, string s1);

    protected void WriteInstructions(IReadOnlyList<RsxVertexInstruction> instructions, ISet<string> blockers)
    {
        foreach (RsxVertexInstruction instruction in instructions)
        {
            RsxVertexLoweringSemantics.AddInstructionBlockers(instruction, blockers);
            string? predicate = AppendPredicate(instruction);
            // Both slots read the original registers before either destination changes.
            RsxVertexSlotValue? vector = AppendSlotValue(instruction, scalar: false, blockers);
            RsxVertexSlotValue? scalar = AppendSlotValue(instruction, scalar: true, blockers);
            AppendWrites(instruction, vector, scalar, predicate, blockers);
        }
    }

    protected void AppendDeclarations(StringBuilder builder)
    {
        AppendRegisterBankDeclaration(builder, vectorType, "V", InputRegisters, wgsl);
        AppendRegisterBankDeclaration(builder, vectorType, "R", TempRegisters, wgsl);
        AppendRegisterBankDeclaration(builder, vectorType, "O", OutputRegisters, wgsl);
    }

    protected void AppendBody(StringBuilder builder)
    {
        AppendRegisterBankInitialization(builder, "R", TempRegisters, _zero);
        string zero = "0.0" + floatSuffix;
        AppendRegisterBankInitialization(builder, "O", OutputRegisters,
            $"{vectorType}({zero}, {zero}, {zero}, 1.0{floatSuffix})");
        if (UsesConditionCodes)
        {
            // NV_vertex_program3 defines both CC registers as EQ on entry.
            // Comparing the raw result with zero preserves LT/EQ/GT/UN.
            builder.AppendLine(wgsl
                ? "  var rsxCc: array<vec4f, 2>;"
                : $"  {vectorType} rsxCc[2];");
            builder.AppendLine($"  rsxCc[0] = {_zero};");
            builder.AppendLine($"  rsxCc[1] = {_zero};");
        }
        builder.Append(_body);
    }

    private string? AppendPredicate(RsxVertexInstruction instruction)
    {
        if (!instruction.CondTestEnabled || instruction.ConditionTest == RsxConditionTest.True)
            return null;

        string predicate = $"rsxPredicate{instruction.Index}";
        string test = RsxShaderComponents.ConditionTestName(instruction.ConditionTest);
        _body.Append(wgsl
            ? $"  let {predicate} = {boolVectorType}("
            : $"  {boolVectorType} {predicate} = {boolVectorType}(");
        for (int component = 0; component < 4; component++)
        {
            if (component != 0)
                _body.Append(", ");
            char channel = RsxShaderComponents.SwizzleChar(instruction.ConditionSwizzle(component));
            _body.Append($"rsxVertexCcTest{test}(rsxCc[{instruction.ConditionRegister}].{channel})");
        }
        _body.AppendLine(");");
        return predicate;
    }

    private RsxVertexSlotValue? AppendSlotValue(
        RsxVertexInstruction instruction,
        bool scalar,
        ISet<string> blockers)
    {
        byte opcode = scalar ? instruction.ScaOpcode : instruction.VecOpcode;
        RsxVertexWriteMask mask = scalar ? instruction.ScalarWriteMask : instruction.VectorWriteMask;
        if (opcode == 0 || mask == RsxVertexWriteMask.None)
            return null;
        string? expression = scalar ? ScalarExpression(instruction) : VectorExpression(instruction);
        if (expression is null)
        {
            RsxVertexLoweringSemantics.AddUnmappedOpcodeBlocker(instruction, scalar, blockers);
            return null;
        }
        if (instruction.Saturate)
            expression = $"clamp({expression}, {_zero}, {_one})";
        string value = $"rsxValue{instruction.Index}{(scalar ? 'S' : 'V')}";
        _body.AppendLine(wgsl
            ? $"  let {value}: vec4f = {expression};"
            : $"  {vectorType} {value} = {expression};");
        return new RsxVertexSlotValue(value, mask);
    }

    private string? ScalarExpression(RsxVertexInstruction instruction)
    {
        string source = ReadSource(instruction, instruction.Source2, 2);
        return instruction.ScalarOpcode switch
        {
            RsxVertexScalarOpcode.Move => source,
            RsxVertexScalarOpcode.Reciprocal => $"(1.0{floatSuffix} / {source})",
            RsxVertexScalarOpcode.ReciprocalClamped =>
                $"clamp(1.0{floatSuffix} / {source}, {vectorType}(5.42101e-20{floatSuffix}), {vectorType}(1.884467e19{floatSuffix}))",
            RsxVertexScalarOpcode.ReciprocalSquareRoot =>
                $"rsxVertexSplat(1.0{floatSuffix} / sqrt(max(({source}).x, 0.0000000001{floatSuffix})))",
            RsxVertexScalarOpcode.LogarithmBase2 =>
                $"log2(max({source}, {vectorType}(0.0000000001{floatSuffix})))",
            RsxVertexScalarOpcode.ExponentBase2 => $"exp2({source})",
            RsxVertexScalarOpcode.Sine => $"sin({source})",
            RsxVertexScalarOpcode.Cosine => $"cos({source})",
            _ => null
        };
    }

    private string? VectorExpression(RsxVertexInstruction instruction)
    {
        RsxSourceSlotMask mask = RsxVertexInstruction.VectorSourceMask(instruction.VectorOpcode);
        string s0 = (mask & RsxSourceSlotMask.Source0) != 0 ? ReadSource(instruction, instruction.Source0, 0) : _zero;
        string s1 = (mask & RsxSourceSlotMask.Source1) != 0 ? ReadSource(instruction, instruction.Source1, 1) : _zero;
        string s2 = (mask & RsxSourceSlotMask.Source2) != 0 ? ReadSource(instruction, instruction.Source2, 2) : _zero;
        return instruction.VectorOpcode switch
        {
            RsxVertexVectorOpcode.Move => s0,
            RsxVertexVectorOpcode.Multiply => $"({s0} * {s1})",
            // NV40 VP ADD uses slots 0 and 2. Slot 1 contains padding.
            RsxVertexVectorOpcode.Add => $"({s0} + {s2})",
            RsxVertexVectorOpcode.MultiplyAdd => $"({s0} * {s1} + {s2})",
            RsxVertexVectorOpcode.Dot3 => $"rsxVertexSplat(dot(({s0}).xyz, ({s1}).xyz))",
            RsxVertexVectorOpcode.DotHomogeneous =>
                $"rsxVertexSplat(dot({vectorType}(({s0}).xyz, 1.0{floatSuffix}), {s1}))",
            RsxVertexVectorOpcode.Dot4 => $"rsxVertexSplat(dot({s0}, {s1}))",
            RsxVertexVectorOpcode.Distance =>
                $"{vectorType}(1.0{floatSuffix}, ({s0}).y * ({s1}).y, ({s0}).z, ({s1}).w)",
            RsxVertexVectorOpcode.Minimum => $"min({s0}, {s1})",
            RsxVertexVectorOpcode.Maximum => $"max({s0}, {s1})",
            RsxVertexVectorOpcode.Fraction => $"fract({s0})",
            RsxVertexVectorOpcode.Floor => $"floor({s0})",
            RsxVertexVectorOpcode.SetFalse => _zero,
            RsxVertexVectorOpcode.SetTrue => _one,
            RsxVertexVectorOpcode.SetSign => $"sign({s0})",
            _ => ComparisonExpression(instruction.VectorOpcode, s0, s1)
        };
    }

    private string ReadSource(RsxVertexInstruction instruction, uint source, int sourceIndex)
    {
        string value = RsxVertexInstruction.SourceRegisterKind(source) switch
        {
            RsxVertexRegisterType.Temporary => $"R[{(source >> 2) & 0x3f}]",
            RsxVertexRegisterType.Input => $"V[{(byte)instruction.InputAttribute}]",
            RsxVertexRegisterType.Constant => ConstantSource(instruction.ConstSource),
            _ => _zero
        };
        value += $".{RsxVertexLoweringSemantics.SourceSwizzle(source)}";
        if (RsxVertexLoweringSemantics.SourceIsAbsolute(instruction, sourceIndex))
            value = $"abs({value})";
        return (source & 0x10000u) != 0 ? $"(-{value})" : value;
    }

    private void AppendWrites(
        RsxVertexInstruction instruction,
        RsxVertexSlotValue? vector,
        RsxVertexSlotValue? scalar,
        string? predicate,
        ISet<string> blockers)
    {
        UsesConditionCodes |= instruction.CondTestEnabled || instruction.CondUpdateEnabled;
        if (vector is { } vectorValue)
        {
            RsxSourceSlotMask mask = RsxVertexInstruction.VectorSourceMask(instruction.VectorOpcode);
            if ((mask & RsxSourceSlotMask.Source0) != 0)
                AddSource(instruction, instruction.Source0);
            if ((mask & RsxSourceSlotMask.Source1) != 0)
                AddSource(instruction, instruction.Source1);
            if ((mask & RsxSourceSlotMask.Source2) != 0)
                AddSource(instruction, instruction.Source2);
            AppendSlot(instruction, false, vectorValue, predicate);
        }
        if (scalar is { } scalarValue)
        {
            if (RsxVertexInstruction.ScalarReadsSource2(instruction.ScalarOpcode))
                AddSource(instruction, instruction.Source2);
            AppendSlot(instruction, true, scalarValue, predicate);
        }

        if (!instruction.CondUpdateEnabled)
            return;
        if (vector.HasValue && scalar.HasValue)
            blockers.Add("vertexDualSlotConditionUpdate=unlowered");
        else if ((vector ?? scalar) is { } selected)
            AppendMaskedWrite($"rsxCc[{instruction.ConditionRegister}]", selected, predicate);
        else
            blockers.Add("vertexConditionUpdateSource=unlowered");
    }

    private void AddSource(RsxVertexInstruction instruction, uint source)
    {
        switch (RsxVertexInstruction.SourceRegisterKind(source))
        {
            case RsxVertexRegisterType.Temporary:
                TempRegisters.Add((int)((source >> 2) & 0x3f));
                break;
            case RsxVertexRegisterType.Input:
                InputRegisters.Add((byte)instruction.InputAttribute);
                break;
        }
    }

    private void AppendSlot(
        RsxVertexInstruction instruction,
        bool scalar,
        RsxVertexSlotValue value,
        string? predicate)
    {
        bool writesOutput = scalar ? instruction.ScaResult : instruction.VecResult;
        if (writesOutput && instruction.Result != RsxVertexResult.None)
        {
            int output = (byte)instruction.Result;
            OutputRegisters.Add(output);
            AppendMaskedWrite($"O[{output}]", value, predicate);
        }

        int temp = scalar ? instruction.ScaDestTemp : instruction.VecDestTemp;
        if (temp != 0x3f)
        {
            TempRegisters.Add(temp);
            AppendMaskedWrite($"R[{temp}]", value, predicate);
        }
    }

    private void AppendMaskedWrite(string destination, RsxVertexSlotValue value, string? predicate)
    {
        if (predicate is null && wgsl && value.Mask == RsxVertexWriteMask.All)
        {
            _body.AppendLine($"  {destination} = {value.Name};");
            return;
        }
        if (predicate is null && !wgsl)
        {
            string mask = RsxShaderComponents.WriteMask(value.Mask);
            _body.AppendLine($"  {destination}.{mask} = {value.Name}.{mask};");
            return;
        }

        for (int component = 0; component < 4; component++)
        {
            var bit = (RsxVertexWriteMask)(1 << (3 - component));
            if ((value.Mask & bit) == 0)
                continue;
            char channel = RsxShaderComponents.SwizzleChar((RsxSwizzleComponent)component);
            if (predicate is null)
                _body.AppendLine($"  {destination}.{channel} = {value.Name}.{channel};");
            else if (wgsl)
                _body.AppendLine($"  if ({predicate}.{channel}) {{ {destination}.{channel} = {value.Name}.{channel}; }}");
            else
                _body.AppendLine($"  if ({predicate}.{channel}) {destination}.{channel} = {value.Name}.{channel};");
        }
    }
}
