#pragma once
#include "types.h"
#include "parser.h"
#include <list>
#include <vector>

struct vertex_program_data { s32 index; f32 value[4]; };
struct vertex_program_exec { u32 data[4]; };

class CCompilerVP {
    mutable std::vector<vertex_program_exec> program;
    std::list<nvfx_relocation> branches, constants;
    int inputs = 0, outputs = 0, registers = 0, reserved = 0;

    void encode(struct nvfx_insn& instruction, u32 operation);
    void routeOutput(struct nvfx_insn& instruction);
    u32 operand(const struct nvfx_src& input, u32 slot);

public:
    CCompilerVP() = default;
    virtual ~CCompilerVP() = default;
    void Compile(CParser *pParser);
    int GetInstructionCount() const { return int(program.size()); }
    vertex_program_exec* GetInstructions() const { return program.data(); }
    int GetNumRegs() const { return registers; }
    int GetInputMask() const { return inputs; }
    int GetOutputMask() const { return outputs; }
    std::list<nvfx_relocation> GetBranchRelocations() const { return branches; }
    std::list<nvfx_relocation> GetConstRelocations() const { return constants; }
};
