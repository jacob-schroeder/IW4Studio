#include "nanolize.h"

#include <array>
#include <initializer_list>
#include <list>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

#include "vpparser.h"
#include "fpparser.h"
#include "compilervp.h"
#include "compilerfp.h"

namespace {

using Instruction = std::array<u32, 4>;

// Compare the full 128-bit instructions, including literal and relocation slots.
template <class Compiler>
void checkProgram(const Compiler& compiler, std::initializer_list<Instruction> expected)
{
    NANOLIZE_CHECK(compiler.GetInstructionCount() == static_cast<int>(expected.size()));
    const auto* program = compiler.GetInstructions();
    NANOLIZE_CHECK(program != nullptr);
    int index = 0;
    for (const auto& instruction : expected) {
        for (unsigned i = 0; i < 4; ++i)
            NANOLIZE_CHECK(program[index].data[i] == instruction[i]);
        ++index;
    }
}

using Fixups = std::vector<std::pair<u32, u32>>;

Fixups vertexFixups(const std::list<nvfx_relocation>& relocations)
{
    Fixups result;
    for (const auto& relocation : relocations)
        result.emplace_back(relocation.location, relocation.target);
    return result;
}

} // namespace

NANOLIZE_TEST(vertex_end_only_emits_one_final_instruction)
{
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse("!!VP2.0\nEND") == 0);
    CCompilerVP compiler;
    compiler.Compile(&parser);

    checkProgram(compiler, {{0x001f9c6c, 0x0000000d, 0x8106c083, 0x60401ffd}});
    NANOLIZE_CHECK(compiler.GetInputMask() == 0);
    NANOLIZE_CHECK(compiler.GetOutputMask() == 0);
    NANOLIZE_CHECK(compiler.GetNumRegs() == 0);
    NANOLIZE_CHECK(compiler.GetBranchRelocations().empty());
    NANOLIZE_CHECK(compiler.GetConstRelocations().empty());
}

NANOLIZE_TEST(fragment_end_only_emits_one_final_instruction)
{
    CFPParser parser;
    NANOLIZE_CHECK(parser.Parse("!!FP2.0\nEND") == 0);
    CCompilerFP compiler;
    compiler.Compile(&parser);

    checkProgram(compiler, {{1, 0, 0, 0}});
    NANOLIZE_CHECK(compiler.GetNumRegs() == 2);
    NANOLIZE_CHECK(compiler.GetFPControl() == 0);
    NANOLIZE_CHECK(compiler.GetInputMask() == 0);
    NANOLIZE_CHECK(compiler.GetTexcoords() == 0);
    NANOLIZE_CHECK(compiler.GetTexcoord2D() == 0);
    NANOLIZE_CHECK(compiler.GetTexcoord3D() == 0);
    NANOLIZE_CHECK(compiler.GetConstRelocations().empty());
}

NANOLIZE_TEST(vertex_transform_and_varying_masks)
{
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse(
        "!!ARBvp1.0\n"
        "TEMP R2;\n"
        "DP4 R2.x, v[vertex.position], c[4];\n"
        "DP4 R2.y, v[vertex.position], c[5];\n"
        "MOV R2.zw, vertex.position;\n"
        "MOV result.position, R2;\n"
        "MOV result.texcoord[7].xy, vertex.texcoord[7].yx;\n"
        "MOV result.color, vertex.color;\n"
        "END\n") == 0);
    CCompilerVP compiler;
    compiler.Compile(&parser);

    NANOLIZE_CHECK(compiler.GetNumRegs() == 3);
    NANOLIZE_CHECK(compiler.GetInputMask() == 0x8009);
    NANOLIZE_CHECK(compiler.GetOutputMask() == 0x200005);
    NANOLIZE_CHECK(compiler.GetBranchRelocations().empty());
    const Fixups constants = {{0, 4}, {1, 5}};
    NANOLIZE_CHECK(vertexFixups(compiler.GetConstRelocations()) == constants);
    checkProgram(compiler, {
        {0x00011c6c, 0x01c0000d, 0x8106c0c3, 0x60411ffc},
        {0x00011c6c, 0x01c0000d, 0x8106c0c3, 0x60409ffc},
        {0x00011c6c, 0x0040000d, 0x8106c083, 0x60407ffc},
        {0x401f9c6c, 0x0040000d, 0x8486c083, 0x6041ff80},
        {0x401f9c6c, 0x00400f20, 0x0106c083, 0x60419fb8},
        {0x401f9c6c, 0x0040030d, 0x8106c083, 0x6041ff85}
    });
}

NANOLIZE_TEST(vertex_branches_target_emitted_instructions_after_pow_expansion)
{
    CCompilerVP compiler;
    {
        CVPParser parser;
        NANOLIZE_CHECK(parser.Parse(
            "!!VP2.0\n"
            "start: MOV R0, v[COL0];\n"
            "BRA finish (EQ.x);\n"
            "POW R0.x, R0.y, c[7].w;\n"
            "CAL start;\n"
            "finish: MOV o[COL0], R0;\n"
            "END\n") == 0);
        compiler.Compile(&parser);
    }

    const Fixups branches = {{1, 6}, {5, 0}};
    const Fixups constants = {{3, 7}};
    NANOLIZE_CHECK(vertexFixups(compiler.GetBranchRelocations()) == branches);
    NANOLIZE_CHECK(vertexFixups(compiler.GetConstRelocations()) == constants);
    NANOLIZE_CHECK(compiler.GetNumRegs() == 2);
    NANOLIZE_CHECK(compiler.GetInputMask() == 8);
    NANOLIZE_CHECK(compiler.GetOutputMask() == 5);
    checkProgram(compiler, {
        {0x00001c6c, 0x0040030d, 0x8106c083, 0x6041fffc},
        {0x001fa800, 0x4800000d, 0x8106c083, 0x605e1ffc},
        {0x001f9c6c, 0x6800000d, 0x8106c08a, 0xa03000fc},
        {0x00009c6c, 0x00800000, 0x02bfc0c3, 0x60411ffc},
        {0x001f9c6c, 0x7000000d, 0x8106c080, 0x00b0007c},
        {0x001f9c6c, 0x5800000d, 0x8106c083, 0x605e1ffc},
        {0x401f9c6c, 0x0040000d, 0x8086c083, 0x6041ff85}
    });
}

NANOLIZE_TEST(fragment_texture_units_and_separate_color_and_depth_outputs)
{
    CFPParser parser;
    NANOLIZE_CHECK(parser.Parse(
        "!!ARBfp1.0\n"
        "#var float2 uv : $vin : TEX0\n"
        "#var float3 dir : $vin : TEX7\n"
        "TEMP R0, R1;\n"
        "TEX R0, f[fragment.texcoord[0]], texture[0], 2D;\n"
        "TXL R1, fragment.texcoord[7], texture[15], CUBE;\n"
        "MUL_SAT result.color, R0, R1;\n"
        "MOV result.depth, R0.z;\n"
        "END\n") == 0);
    CCompilerFP compiler;
    compiler.Compile(&parser);

    NANOLIZE_CHECK(compiler.GetNumRegs() == 4);
    NANOLIZE_CHECK(compiler.GetInputMask() == 0x204000);
    NANOLIZE_CHECK(compiler.GetFPControl() == 0x4e);
    NANOLIZE_CHECK(compiler.GetTexcoords() == 0x81);
    NANOLIZE_CHECK(compiler.GetTexcoord2D() == 1);
    NANOLIZE_CHECK(compiler.GetTexcoord3D() == 0x80);
    NANOLIZE_CHECK(compiler.GetConstRelocations().empty());
    checkProgram(compiler, {
        {0x17009e04, 0x1c9dc801, 0x0001c800, 0x3fe1c800},
        {0x2f1f7e06, 0x1c9dc801, 0x0001fe01, 0x3fe1c800},
        {0x82001e00, 0x1c9dc808, 0x0001c80c, 0x0001c800},
        {0x01001e03, 0x1c9d5408, 0x0001c800, 0x0001c800}
    });
}

NANOLIZE_TEST(fragment_immediate_data_and_repeated_external_constant)
{
    CCompilerFP compiler;
    {
        CFPParser parser;
        NANOLIZE_CHECK(parser.Parse(
            "!!ARBfp1.0\n"
            "#const c[2] = 1.5 -2 0.125\n"
            "MUL R3, fragment.color, c[7];\n"
            "ADD R3, R3, c[2];\n"
            "MAD result.color, R3, c[7].w, -R3;\n"
            "END\n") == 0);
        compiler.Compile(&parser);
    }

    NANOLIZE_CHECK(compiler.GetNumRegs() == 4);
    NANOLIZE_CHECK(compiler.GetInputMask() == 5);
    NANOLIZE_CHECK(compiler.GetFPControl() == 0x40);
    Fixups constants;
    for (const auto& relocation : compiler.GetConstRelocations())
        constants.emplace_back(relocation.offset, relocation.index);
    const Fixups expected = {{1, 7}, {5, 7}};
    NANOLIZE_CHECK(constants == expected);
    checkProgram(compiler, {
        {0x02003e06, 0x1c9dc801, 0x0001c802, 0x0001c800},
        {0, 0, 0, 0},
        {0x03001e06, 0x1c9dc80c, 0x0001c802, 0x0001c800},
        {0x3fc00000, 0xc0000000, 0x3e000000, 0},
        {0x04001e01, 0x1c9dc80c, 0x0001fe02, 0x0003c80c},
        {0, 0, 0, 0}
    });
}

NANOLIZE_TEST(fragment_vector_kill_and_conditional_kill)
{
    CFPParser vectorParser;
    NANOLIZE_CHECK(vectorParser.Parse(
        "!!ARBfp1.0\nKIL -f[fragment.facing].x;\nMOV result.color, fragment.color.secondary;\nEND\n") == 0);
    CCompilerFP vectorProgram;
    vectorProgram.Compile(&vectorParser);

    CFPParser conditionParser;
    NANOLIZE_CHECK(conditionParser.Parse("!!FP2.0\nKIL (LT.w);\nMOV o[COLH], f[COL0];\nEND") == 0);
    CCompilerFP conditionProgram;
    conditionProgram.Compile(&conditionParser);

    NANOLIZE_CHECK(vectorProgram.GetFPControl() == 0xc0);
    NANOLIZE_CHECK(vectorProgram.GetInputMask() == 0xa);
    NANOLIZE_CHECK(vectorProgram.GetTexcoords() == 0);
    checkProgram(vectorProgram, {
        {0x4101df7e, 0x1c9e0001, 0x0001c800, 0x0001c800},
        {0x52001e7e, 0x1c85c800, 0x0001c800, 0x0001c800},
        {0x01005e01, 0x1c9dc801, 0x0001c800, 0x0001c800}
    });
    NANOLIZE_CHECK(conditionProgram.GetFPControl() == 0x80);
    NANOLIZE_CHECK(conditionProgram.GetInputMask() == 5);
    checkProgram(conditionProgram, {
        {0x52001e7e, 0x1fe5c800, 0x0001c800, 0x0001c800},
        {0x01003e81, 0x1c9dc801, 0x0001c800, 0x0001c800}
    });
}

NANOLIZE_TEST(fragment_finish_partial_input_then_assemble_with_a_fresh_parser)
{
    CCompilerFP resumed;
    {
        CFPParser parser;
        std::string message;
        try {
            parser.Parse("!!ARBfp1.0\n#const c[7] = 1 -2 0 0.5\nMOV R0, c[7];\n");
        } catch (const std::runtime_error& error) {
            message = error.what();
        }
        NANOLIZE_CHECK(message == "Fragment assembly is missing END.");
        NANOLIZE_CHECK(parser.Parse("!!ARBfp1.0\nMOV result.color, R0;\nEND") == 0);
        resumed.Compile(&parser);
    }

    // The same register in a new compilation has no literal binding.
    CCompilerFP fresh;
    {
        CFPParser parser;
        NANOLIZE_CHECK(parser.Parse("!!ARBfp1.0\nMOV R0, c[7];\nMOV result.color, R0;\nEND") == 0);
        fresh.Compile(&parser);
    }
    const auto bindings = fresh.GetConstRelocations();
    NANOLIZE_CHECK(bindings.size() == 1);
    NANOLIZE_CHECK(bindings.front().index == 7);
    NANOLIZE_CHECK(bindings.front().offset == 1);
    checkProgram(fresh, {
        {0x01001e02, 0x1c9dc802, 0x0001c800, 0x0001c800},
        {0, 0, 0, 0},
        {0x01001e01, 0x1c9dc804, 0x0001c800, 0x0001c800}
    });

    NANOLIZE_CHECK(resumed.GetConstRelocations().empty());
    checkProgram(resumed, {
        {0x01001e02, 0x1c9dc802, 0x0001c800, 0x0001c800},
        {0x3f800000, 0xc0000000, 0, 0x3f000000},
        {0x01001e01, 0x1c9dc804, 0x0001c800, 0x0001c800}
    });
}
