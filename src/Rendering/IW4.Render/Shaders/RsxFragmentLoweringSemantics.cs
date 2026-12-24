using static IW4.Render.Shaders.RsxShaderComponents;

namespace IW4.Render.Shaders;

internal static class RsxFragmentLoweringSemantics
{
    internal static void AddProgramBlockers(
        RsxFragmentProgramIr program,
        ISet<string> blockers)
    {
        if (!program.HasValidUpload)
            blockers.Add("pixelUploadHeader=invalid");
        if (!program.ProgramControl.IsValid)
            blockers.Add("fragmentProgramControl=invalid");
        AddAmbiguousSamplerShapeBlockers(program.SamplerFeatureProfile, blockers);
        if (program.Instructions.IsEmpty)
            blockers.Add("pixelInstructions=missing");
    }

    private static void AddAmbiguousSamplerShapeBlockers(
        RsxFragmentSamplerFeatureProfile profile,
        ISet<string> blockers)
    {
        foreach (RsxFragmentSamplerFeature entry in profile.Entries)
        {
            bool cube = HasFeature(entry.Features, RsxFragmentSamplerFeatures.Cube);
            bool shadow = HasFeature(entry.Features, RsxFragmentSamplerFeatures.Shadow);
            bool volume = HasFeature(entry.Features, RsxFragmentSamplerFeatures.Volume);
            if (cube && shadow)
                blockers.Add($"fragmentSamplerDest{entry.Destination}=unsupportedAmbiguousCubeAndShadowShape");
            if (volume && (cube || shadow))
                blockers.Add($"fragmentSamplerDest{entry.Destination}=unsupportedAmbiguousVolumeShape");
        }
    }

    internal static bool HasFeature(
        RsxFragmentSamplerFeatures features,
        RsxFragmentSamplerFeatures feature) => (features & feature) != 0;

    internal static bool HasInputSource(RsxFragmentInstruction instruction) =>
        HasSource(instruction, RsxFragmentRegisterType.Input);

    private static bool HasSource(RsxFragmentInstruction instruction, RsxFragmentRegisterType kind)
    {
        int count = instruction.OperandCount;
        return (count > 0 && instruction.Source0Operand.RegisterKind == kind) ||
               (count > 1 && instruction.Source1Operand.RegisterKind == kind) ||
               (count > 2 && instruction.Source2Operand.RegisterKind == kind);
    }

    internal static bool IsFenceNoOp(RsxFragmentInstruction instruction) =>
        !instruction.IsControlFlow &&
        (instruction.OpcodeType is RsxFragmentOpcode.FenceT or RsxFragmentOpcode.FenceB) &&
        (instruction.Dst & 0xff00ffffu) ==
        ((0x40u | instruction.Opcode) << 24 | 0x001e7eu) &&
        instruction.Src0 == 0x1c9dc800u &&
        instruction.Src1 == 0x0001c800u &&
        instruction.Src2 == 0x0001c800u &&
        instruction.NoDest &&
        !instruction.End &&
        !instruction.Saturate &&
        instruction.Scale == RsxFragmentResultScale.None &&
        !instruction.CondWriteEnabled &&
        instruction.ConditionTest == RsxConditionTest.True;

    internal static void AddInstructionBlockers(
        RsxFragmentInstruction instruction,
        ISet<string> blockers)
    {
        if (instruction.Scale == RsxFragmentResultScale.Reserved4)
            blockers.Add("fragmentScale4=unmapped");
        if (instruction.ExpandedTexture && instruction.IsTexture)
            blockers.Add("fragmentTextureExpand=unlowered");
        if (instruction.UsesIndexedInput && HasInputSource(instruction))
            blockers.Add("fragmentIndexedInput=unlowered");
        for (int sourceIndex = 0; sourceIndex < instruction.OperandCount; sourceIndex++)
        {
            RsxFragmentPrecision precision = instruction.SourcePrecision(sourceIndex);
            if (precision is RsxFragmentPrecision.Reserved6 or RsxFragmentPrecision.Reserved7)
                blockers.Add($"fragmentSource{sourceIndex}Precision={(byte)precision}_unmapped");
        }
        if (HasSource(instruction, RsxFragmentRegisterType.Unknown3))
            blockers.Add("fragmentSourceRegisterType3=unmapped");
    }

    internal static bool TextureExpressionSupported(
        RsxFragmentInstruction instruction,
        RsxFragmentSamplerFeatures features,
        ISet<string> blockers)
    {
        bool cube = HasFeature(features, RsxFragmentSamplerFeatures.Cube);
        bool shadow = HasFeature(features, RsxFragmentSamplerFeatures.Shadow);
        bool volume = HasFeature(features, RsxFragmentSamplerFeatures.Volume);
        if (shadow &&
            instruction.OpcodeType is not RsxFragmentOpcode.Texture and not RsxFragmentOpcode.TextureProjective)
        {
            blockers.Add($"fragmentShadowSamplerDest{instruction.TextureUnit}=opcode0x{instruction.Opcode:X2}_unlowered");
            return false;
        }
        if (instruction.OpcodeType != RsxFragmentOpcode.TextureProjective)
            return true;
        if (cube)
            blockers.Add($"fragmentCubeSamplerDest{instruction.TextureUnit}=projectiveTextureOpcodeUnlowered");
        if (volume)
            blockers.Add($"fragmentVolumeSamplerDest{instruction.TextureUnit}=projectiveTextureOpcodeUnlowered");
        return !cube && !volume;
    }

    // Reserved4 has already been reported by the instruction validator.
    internal static string? ScaleFactor(RsxFragmentResultScale scale) => scale switch
    {
        RsxFragmentResultScale.MultiplyBy2 => "2.0",
        RsxFragmentResultScale.MultiplyBy4 => "4.0",
        RsxFragmentResultScale.MultiplyBy8 => "8.0",
        RsxFragmentResultScale.DivideBy2 => "0.5",
        RsxFragmentResultScale.DivideBy4 => "0.25",
        RsxFragmentResultScale.DivideBy8 => "0.125",
        _ => null
    };

    internal static bool WritesExpression(RsxFragmentInstruction instruction) =>
        instruction.WriteMask != RsxFragmentWriteMask.None &&
        (!instruction.NoDest || instruction.CondWriteEnabled);

    internal static bool SourcePrecisionIsIgnored(
        RsxFragmentInstruction instruction,
        RsxFragmentOperand operand) =>
        operand.RegisterKind == RsxFragmentRegisterType.Input &&
        instruction.SourceAttribute is RsxFragmentInputAttribute.Color0 or
            RsxFragmentInputAttribute.Color1 or RsxFragmentInputAttribute.SignedSideArea;

    internal static void AddUnsupportedInputBlocker(
        RsxFragmentInputAttribute input,
        ISet<string> blockers)
    {
        if (input == RsxFragmentInputAttribute.Fog)
            blockers.Add("fragmentFogInput=unlowered");
        else if (input is RsxFragmentInputAttribute.TextureCoordinate8 or
                 RsxFragmentInputAttribute.TextureCoordinate9)
            blockers.Add($"fragmentTexcoord{(byte)input - (byte)RsxFragmentInputAttribute.TextureCoordinate0}Input=unlowered");
        else
            blockers.Add($"fragmentInput{(byte)input}=unmapped");
    }

    internal static string ColorExportRegisterName(bool fp32Exports, int colorTarget) =>
        $"{(fp32Exports ? 'R' : 'H')}[{ColorExportRegisterIndex(fp32Exports, colorTarget)}]";

    internal static int ColorExportRegisterIndex(bool fp32Exports, int colorTarget) =>
        (fp32Exports, colorTarget) switch
        {
            (true, 0) or (false, 0) => 0,
            (true, 1) => 2,
            (true, 2) => 3,
            (true, 3) => 4,
            (false, 1) => 4,
            (false, 2) => 6,
            (false, 3) => 8,
            _ => throw new ArgumentOutOfRangeException(nameof(colorTarget))
        };

    internal static bool DestinationPrecisionIsIgnored(RsxFragmentInstruction instruction)
    {
        if (instruction.DestinationPrecision is RsxFragmentPrecision.Real or RsxFragmentPrecision.Half)
            return true;
        if (instruction.OpcodeType is
            RsxFragmentOpcode.Normalize or RsxFragmentOpcode.Maximum or RsxFragmentOpcode.Minimum or
            RsxFragmentOpcode.Cosine or RsxFragmentOpcode.Sine or RsxFragmentOpcode.Reflection or
            RsxFragmentOpcode.Fraction or RsxFragmentOpcode.Lighting or
            RsxFragmentOpcode.LightingFinal or RsxFragmentOpcode.LogarithmBase2)
            return true;
        return instruction.OpcodeType == RsxFragmentOpcode.Move &&
               instruction.DestFp16 &&
               instruction.Source0Operand.RegisterKind == RsxFragmentRegisterType.Temporary &&
               instruction.Source0Operand.Fp16;
    }

    internal static bool ResultIsAlreadyHalf(RsxFragmentInstruction instruction)
    {
        // Set results remain exactly binary16 under the supported power-of-two scales.
        if (instruction.OpcodeType is
            RsxFragmentOpcode.SetLessThan or RsxFragmentOpcode.SetGreaterThanOrEqual or
            RsxFragmentOpcode.SetLessThanOrEqual or RsxFragmentOpcode.SetGreaterThan or
            RsxFragmentOpcode.SetNotEqual or RsxFragmentOpcode.SetEqual or
            RsxFragmentOpcode.SetTrue or RsxFragmentOpcode.SetFalse)
            return true;
        if (instruction.OpcodeType != RsxFragmentOpcode.Move ||
            instruction.Scale != RsxFragmentResultScale.None || instruction.OperandCount == 0)
            return false;
        RsxFragmentOperand source = instruction.Source0Operand;
        // Moving an H-register only swizzles or changes sign bits.
        if (source.RegisterKind == RsxFragmentRegisterType.Temporary && source.Fp16)
            return true;
        return instruction.SourcePrecision(0) == RsxFragmentPrecision.Half &&
               !SourcePrecisionIsIgnored(instruction, source);
    }

    internal static RsxFragmentControlFlowPlan? TryCreateControlFlowPlan(
        IReadOnlyList<RsxFragmentInstruction> instructions)
    {
        RsxFragmentInstruction? flow = null;
        foreach (RsxFragmentInstruction instruction in instructions)
        {
            if (!instruction.IsControlFlow)
                continue;
            if (flow.HasValue)
                return null;
            flow = instruction;
        }
        if (flow is not { } branch || instructions.Count == 0 ||
            branch.ConditionWriteRegister1 || branch.CondWriteEnabled || !branch.NoDest ||
            branch.WriteMask != RsxFragmentWriteMask.None || branch.Saturate ||
            branch.Scale != RsxFragmentResultScale.None)
            return null;
        int programEndOffset = ProgramEndOffset(instructions);
        if (branch.OpcodeType == RsxFragmentOpcode.Return)
            return new RsxFragmentControlFlowPlan(branch.Index, programEndOffset, true);
        if (branch.OpcodeType != RsxFragmentOpcode.If || (branch.Src1 & 0x7fff_ffffu) != branch.Src2)
            return null;
        uint targetSlot = branch.Src2 >> 2;
        if (targetSlot > (uint)(int.MaxValue / 16))
            return null;
        int closeOffset = checked(instructions[0].Offset + (int)targetSlot * 16);
        bool targetExists = closeOffset == programEndOffset ||
            instructions.Any(instruction => instruction.Offset == closeOffset);
        if (!targetExists || closeOffset <= branch.Offset)
            return null;
        return new RsxFragmentControlFlowPlan(branch.Index, closeOffset, false);
    }

    internal static int ProgramEndOffset(IReadOnlyList<RsxFragmentInstruction> instructions) =>
        instructions.Count == 0 ? 0 : instructions.Max(instruction =>
            checked(instruction.Offset + instruction.ByteCount));

    internal static string Swizzle(RsxFragmentOperand operand) =>
        string.Create(4, operand, static (span, value) =>
        {
            span[0] = SwizzleChar(value.SwizzleX);
            span[1] = SwizzleChar(value.SwizzleY);
            span[2] = SwizzleChar(value.SwizzleZ);
            span[3] = SwizzleChar(value.SwizzleW);
        });
}
