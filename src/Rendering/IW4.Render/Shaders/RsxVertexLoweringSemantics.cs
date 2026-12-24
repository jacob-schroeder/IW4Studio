using IW4.Game.Assets.TechniqueSet;

namespace IW4.Render.Shaders;

internal static class RsxVertexLoweringSemantics
{
    internal static void AddProgramBlockers(
        RsxVertexProgramIr program,
        ISet<string> blockers)
    {
        if (!program.HasValidUpload)
            blockers.Add("vertexUploadHeader=invalid");
        if (program.Instructions.IsEmpty)
            blockers.Add("vertexInstructions=missing");
    }

    internal static void AddInstructionBlockers(
        RsxVertexInstruction instruction,
        ISet<string> blockers)
    {
        if (instruction.HasControlFlow)
            blockers.Add("vertexBranchControlFlow=unlowered");
        if (instruction.IndexConst)
            blockers.Add("vertexIndexedConstants=unlowered");
        if (instruction.ConstSource >= RsxVertexConstantLayout.Count && ReadsConstant(instruction))
            blockers.Add($"vertexConstant{instruction.ConstSource}=unmapped");
    }

    internal static void AddUnmappedOpcodeBlocker(
        RsxVertexInstruction instruction,
        bool scalar,
        ISet<string> blockers)
    {
        byte opcode = scalar ? instruction.ScaOpcode : instruction.VecOpcode;
        blockers.Add(
            $"vertex{(scalar ? "Scalar" : "Vector")}Opcode0x{opcode:X2}=unmapped");
    }

    internal static bool ReadsConstant(
        RsxVertexInstruction instruction)
    {
        if (instruction.VectorOpcode != RsxVertexVectorOpcode.Nop &&
            instruction.VectorWriteMask != RsxVertexWriteMask.None)
        {
            RsxSourceSlotMask mask =
                RsxVertexInstruction.VectorSourceMask(instruction.VectorOpcode);
            if (((mask & RsxSourceSlotMask.Source0) != 0 &&
                 RsxVertexInstruction.SourceRegisterKind(instruction.Source0) ==
                 RsxVertexRegisterType.Constant) ||
                ((mask & RsxSourceSlotMask.Source1) != 0 &&
                 RsxVertexInstruction.SourceRegisterKind(instruction.Source1) ==
                 RsxVertexRegisterType.Constant) ||
                ((mask & RsxSourceSlotMask.Source2) != 0 &&
                 RsxVertexInstruction.SourceRegisterKind(instruction.Source2) ==
                 RsxVertexRegisterType.Constant))
            {
                return true;
            }
        }

        return instruction.ScalarOpcode != RsxVertexScalarOpcode.Nop &&
            instruction.ScalarWriteMask != RsxVertexWriteMask.None &&
            RsxVertexInstruction.ScalarReadsSource2(instruction.ScalarOpcode) &&
            RsxVertexInstruction.SourceRegisterKind(instruction.Source2) ==
                RsxVertexRegisterType.Constant;
    }

    internal static string SourceSwizzle(uint source) =>
        string.Create(4, source, static (span, value) =>
        {
            span[0] = RsxShaderComponents.SwizzleChar((RsxSwizzleComponent)((value >> 14) & 3));
            span[1] = RsxShaderComponents.SwizzleChar((RsxSwizzleComponent)((value >> 12) & 3));
            span[2] = RsxShaderComponents.SwizzleChar((RsxSwizzleComponent)((value >> 10) & 3));
            span[3] = RsxShaderComponents.SwizzleChar((RsxSwizzleComponent)((value >> 8) & 3));
        });

    internal static bool SourceIsAbsolute(
        RsxVertexInstruction instruction,
        int sourceIndex) => sourceIndex switch
    {
        0 => instruction.Source0Abs,
        1 => instruction.Source1Abs,
        _ => instruction.Source2Abs
    };
}
