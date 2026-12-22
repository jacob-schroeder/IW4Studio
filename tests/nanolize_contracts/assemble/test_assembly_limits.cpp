#include "nanolize.h"

#include <algorithm>
#include <array>
#include <stdexcept>
#include <string>

#include "vpparser.h"
#include "fpparser.h"
#include "compilervp.h"
#include "compilerfp.h"

namespace {

template <class Parser>
std::string parseError(const std::string& source)
{
    Parser parser;
    try {
        parser.Parse(source.c_str());
    } catch (const std::runtime_error& error) {
        return error.what();
    }
    return {};
}

template <class Parser, class Compiler>
std::string compileError(const std::string& source)
{
    Parser parser;
    Compiler compiler;
    parser.Parse(source.c_str());
    try {
        compiler.Compile(&parser);
    } catch (const std::runtime_error& error) {
        return error.what();
    }
    return {};
}

template <class Compiler>
void checkInstruction(const Compiler& compiler, int index, std::array<u32, 4> expected)
{
    NANOLIZE_CHECK(index < compiler.GetInstructionCount());
    const auto* code = compiler.GetInstructions();
    NANOLIZE_CHECK(code != nullptr);
    NANOLIZE_CHECK(std::equal(expected.begin(), expected.end(), code[index].data));
}

std::string vertexNops(int count)
{
    std::string source = "!!ARBvp1.0\n";
    for (int i = 0; i < count; ++i)
        source += "NOP;\n";
    return source;
}

} // namespace

NANOLIZE_TEST(vertex_accepts_512_instructions_before_end)
{
    const auto source = vertexNops(512);
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse((source + "END").c_str()) == 0);
    CCompilerVP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 512);
    for (int i = 0; i < 511; ++i)
        checkInstruction(compiler, i, {0x001f9c6c, 0x0000000d, 0x8106c083, 0x60401ffc});
    checkInstruction(compiler, 511, {0x001f9c6c, 0x0000000d, 0x8106c083, 0x60401ffd});

    NANOLIZE_CHECK(parseError<CVPParser>(source + "NOP;\nEND") == "Too many vertex instructions.");
}

NANOLIZE_TEST(vertex_limit_applies_after_instruction_expansion)
{
    const std::string tail = "POW R0.x, R0.y, c[7].w;\nEND";
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse((vertexNops(509) + tail).c_str()) == 0);
    CCompilerVP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 512);
    checkInstruction(compiler, 509, {0x001f9c6c, 0x6800000d, 0x8106c08a, 0xa03000fc});
    checkInstruction(compiler, 510, {0x00009c6c, 0x00800000, 0x02bfc0c3, 0x60411ffc});
    checkInstruction(compiler, 511, {0x001f9c6c, 0x7000000d, 0x8106c080, 0x00b0007d});
    const auto relocations = compiler.GetConstRelocations();
    NANOLIZE_CHECK(relocations.size() == 1);
    NANOLIZE_CHECK(relocations.front().location == 510);
    NANOLIZE_CHECK(relocations.front().target == 7);

    const auto error = compileError<CVPParser, CCompilerVP>(vertexNops(510) + tail);
    NANOLIZE_CHECK(error == "Vertex program exceeds the supported Cg limit of 512 instructions.");
}

NANOLIZE_TEST(fragment_instruction_limit_includes_end)
{
    std::string source = "!!FP2.0\n";
    for (int i = 0; i < 1023; ++i)
        source += "MOV R0, f[0];\n";
    CFPParser parser;
    NANOLIZE_CHECK(parser.Parse((source + "END").c_str()) == 0);
    CCompilerFP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 1023);
    for (int i = 0; i < 1022; ++i)
        checkInstruction(compiler, i, {0x01001e00, 0x1c9dc801, 0x0001c800, 0x0001c800});
    checkInstruction(compiler, 1022, {0x01001e01, 0x1c9dc801, 0x0001c800, 0x0001c800});

    NANOLIZE_CHECK(parseError<CFPParser>(source + "MOV R0, f[0];\nEND") == "Too many fragment instructions.");
}

NANOLIZE_TEST(vertex_last_temporary_and_input)
{
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse("!!ARBvp1.0\nMOV R31, v[15];\nMOV o[HPOS], R31;\nEND") == 0);
    CCompilerVP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetNumRegs() == 32);
    NANOLIZE_CHECK(compiler.GetInputMask() == 0x8000);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 2);
    checkInstruction(compiler, 0, {0x000f9c6c, 0x00400f0d, 0x8106c083, 0x6041fffc});
    checkInstruction(compiler, 1, {0x401f9c6c, 0x0040000d, 0xbe86c083, 0x6041ff81});

    const auto badInput = compileError<CVPParser, CCompilerVP>("!!VP2.0\nMOV R0, v[16];\nEND");
    NANOLIZE_CHECK(badInput == "Vertex input register is out of range.");
    const auto badTemp = compileError<CVPParser, CCompilerVP>("!!VP2.0\nMOV R32, v[0];\nEND");
    NANOLIZE_CHECK(badTemp == "No vertex temporary register left to allocate.");
    const auto noScratch = compileError<CVPParser, CCompilerVP>("!!VP2.0\nPOW R31, v[0], c[1];\nEND");
    NANOLIZE_CHECK(noScratch == "No vertex temporary register left to allocate.");
}

NANOLIZE_TEST(fragment_last_temporary_and_varying)
{
    CFPParser parser;
    NANOLIZE_CHECK(parser.Parse("!!ARBfp1.0\nMOV R47, f[11];\nMOV o[COLR], R47;\nEND") == 0);
    CCompilerFP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetNumRegs() == 48);
    NANOLIZE_CHECK(compiler.GetInputMask() == 0x200000);
    NANOLIZE_CHECK(compiler.GetTexcoords() == 0x80);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 2);
    checkInstruction(compiler, 0, {0x01017e5e, 0x1c9dc801, 0x0001c800, 0x3fe1c800});
    checkInstruction(compiler, 1, {0x01001e01, 0x1c9dc8bc, 0x0001c800, 0x0001c800});

    for (int index : {12, 13, 15}) {
        const auto badInput = compileError<CFPParser, CCompilerFP>(
            "!!FP2.0\nMOV R0, f[" + std::to_string(index) + "];\nEND");
        NANOLIZE_CHECK(badInput == "Fragment input register is out of range.");
    }
    for (const char* reg : {"R48", "H48", "o[48]"}) {
        const auto badReg = compileError<CFPParser, CCompilerFP>(
            std::string("!!FP2.0\nMOV ") + reg + ", f[0];\nEND");
        NANOLIZE_CHECK(badReg == "Fragment temporary or output register is out of range.");
    }
}

NANOLIZE_TEST(fragment_full_register_file_needs_spare_for_output_or_expansion)
{
    std::string source = "!!ARBfp1.0\n";
    for (int i = 0; i < 48; ++i)
        source += "MOV R" + std::to_string(i) + ", fragment.color;\n";
    const auto conflict = compileError<CFPParser, CCompilerFP>(source + "MOV result.color, R0;\nEND");
    NANOLIZE_CHECK(conflict == "No fragment temporary register left to separate an output.");
    const auto expansion = compileError<CFPParser, CCompilerFP>(source + "POW R0, R1.x, R2.w;\nEND");
    NANOLIZE_CHECK(expansion == "No fragment temporary register left to allocate.");
}

NANOLIZE_TEST(assembly_line_length_boundary)
{
    const auto line = "#" + std::string(253, 'a');
    CVPParser vertex;
    CFPParser fragment;
    NANOLIZE_CHECK(vertex.Parse(("!!VP2.0\n" + line + "\nEND").c_str()) == 0);
    NANOLIZE_CHECK(fragment.Parse(("!!FP2.0\n" + line + "\nEND").c_str()) == 0);
    NANOLIZE_CHECK(vertex.GetInstructionCount() == 1);
    NANOLIZE_CHECK(fragment.GetInstructionCount() == 1);
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\n" + line + "a\nEND") ==
                   "Vertex assembly line exceeds parser capacity.");
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\n" + line + "a\nEND") ==
                   "Fragment assembly line exceeds parser capacity.");
}
