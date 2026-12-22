#pragma once

#include "parser.h"
#include <list>
#include <vector>

enum { NUM_HW_REGS = 48 };

struct fragment_program_data {
    u32 offset;
    s32 index, user;
};

struct fragment_program_exec { u32 data[4]; };

class CCompilerFP {
    struct Emitter;
    mutable std::vector<fragment_program_exec> program;
    std::list<fragment_program_data> patches;
    std::vector<u32> loops, repeats, choices;
    int highWater = 2, flags = 0;
    int coordinates = 0, planar = 0, spatial = 0;
    u32 inputs = 0, last = 0;
    u64 occupied = 0, halves = 0;

public:
    CCompilerFP() = default;
    virtual ~CCompilerFP() = default;
    void Compile(CParser *pParser);

    int GetInstructionCount() const { return static_cast<int>(program.size()); }
    fragment_program_exec *GetInstructions() const { return program.empty() ? nullptr : program.data(); }
    std::list<fragment_program_data> GetConstRelocations() const { return patches; }
    int GetNumRegs() const { return highWater; }
    int GetFPControl() const { return flags; }
    u32 GetInputMask() const { return inputs; }
    int GetTexcoords() const { return coordinates; }
    int GetTexcoord2D() const { return planar; }
    int GetTexcoord3D() const { return spatial; }
};
