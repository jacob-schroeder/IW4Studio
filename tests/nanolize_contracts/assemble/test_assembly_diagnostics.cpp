#include "nanolize.h"

#include <stdexcept>
#include <string>

#include "vpparser.h"
#include "fpparser.h"
#include "compilervp.h"
#include "compilerfp.h"

namespace {

struct Rejection {
    const char* source;
    const char* message;
};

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
    NANOLIZE_CHECK(parser.Parse(source.c_str()) == 0);
    try {
        compiler.Compile(&parser);
    } catch (const std::runtime_error& error) {
        return error.what();
    }
    return {};
}

} // namespace

NANOLIZE_TEST(missing_program_or_terminator)
{
    for (const char* source : {"", "END", "!!FP2.0\nEND", "!!ARBvp1.0\nMOV result.position, v[0];\n"})
        NANOLIZE_CHECK(parseError<CVPParser>(source) == "Vertex assembly is missing END.");
    for (const char* source : {"", "END", "!!VP2.0\nEND", "!!ARBfp1.0\nMOV result.color, f[1];\n"})
        NANOLIZE_CHECK(parseError<CFPParser>(source) == "Fragment assembly is missing END.");
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\nEND R0") == "Unsupported vertex END suffix or operand.");
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\nEND_SAT") == "Unsupported vertex END suffix or operand.");
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\nEND R0") == "Unexpected fragment END operand.");
}

NANOLIZE_TEST(vertex_declaration_and_opcode_diagnostics)
{
    const Rejection cases[] = {
        {"OPTION NV_vertex_program2", "Unsupported vertex option."},
        {"TEMP", "Missing vertex temporary declaration."},
        {"TEMP R0, H1", "Unsupported vertex temporary declaration."},
        {"ADDRESS", "Missing vertex address declaration."},
        {"ADDRESS A0, A2", "Unsupported vertex address declaration."},
        {"MYSTERY R0, R1", "Unsupported vertex opcode or declaration: MYSTERY"},
        {"MOVC1 R0, v[0]", "Unsupported vertex opcode suffix: MOVC1"},
        {"MOV_SATX R0, v[0]", "Unsupported vertex opcode suffix: MOV_SATX"},
        {"NOP R0", "Unexpected vertex NOP operand."},
        {"BRA", "Missing vertex branch destination."},
        {"BRA nowhere_2 (GT.x)", "Vertex identifier not found: nowhere_2"}
    };
    for (const auto& item : cases)
        NANOLIZE_CHECK(parseError<CVPParser>(
            std::string("!!ARBvp1.0\n") + item.source + ";\nEND") == item.message);
}

NANOLIZE_TEST(vertex_destination_and_source_diagnostics)
{
    const Rejection cases[] = {
        {"MOV", "Missing vertex destination operand."},
        {"MOV R0", "Missing vertex source operand."},
        {"MOV R0, R1, R2", "Too many vertex operands."},
        {"MOV v[0], R1", "Unsupported vertex destination: v[0]"},
        {"MOV o[HPOS, R0", "Unsupported vertex output operand."},
        {"MOV R0, v[NRML", "Unsupported vertex input operand."},
        {"MOV R0, vertex.unknown", "Unsupported source operand."},
        {"MOV R0., R1", "Empty destination mask."},
        {"MOV R0.yx, R1", "Unsupported destination suffix: x"},
        {"MOV R0, R1.", "Empty source swizzle."},
        {"MOV R0, R1.xyzwx", "Unsupported source suffix: x"},
        {"MOV R0, -|R1.x", "Unterminated absolute source operand."},
        {"MOV R0(LT.x, R1", "Unterminated destination condition."},
        {"BRA target (NE2.y)", "Unsupported condition register."}
    };
    for (const auto& item : cases)
        NANOLIZE_CHECK(parseError<CVPParser>(
            std::string("!!VP2.0\n") + item.source + ";\nEND") == item.message);
}

NANOLIZE_TEST(fragment_declaration_and_operand_diagnostics)
{
    const Rejection cases[] = {
        {"OPTION NV_fragment_program3", "Unsupported fragment option: NV_fragment_program3"},
        {"TEMP R0x", "Unsupported fragment temporary declaration."},
        {"TEMP A0", "Unsupported temporary register."},
        {"OUTPUT col", "Incomplete fragment output declaration."},
        {"SHORT OUTPUT col = result.unknown", "Unsupported fragment output declaration."},
        {"BOGUS R0", "Unsupported fragment opcode or declaration: BOGUS"},
        {"TEXH R0, f[TEX0], texture[0], 2D", "Unsupported fragment opcode or declaration: TEXH"},
        {"MOV", "Missing fragment destination operand."},
        {"MAD R0, R1, R2", "Missing fragment source operand."},
        {"MOV R0, R1, R2", "Too many fragment operands."},
        {"MOV o[COLR, R0", "Unsupported fragment output operand."},
        {"MOV R0, f[UNKNOWN]", "Unsupported fragment input operand."},
        {"MOV R0, c[17", "Unterminated fragment constant operand."},
        {"MOV R0, c[-1]", "Unsupported source operand."},
        {"ENDIF R0", "Unexpected fragment operand."},
        {"KIL", "Missing fragment condition operand."},
        {"KIL (EQ.", "Empty condition swizzle."},
        {"KIL (LT.x", "Unterminated fragment condition."},
        {"KIL GT.xyzww", "Unsupported fragment condition suffix."},
        {"IF ZZ", "Unsupported condition operand: ZZ"}
    };
    for (const auto& item : cases)
        NANOLIZE_CHECK(parseError<CFPParser>(
            std::string("!!ARBfp1.0\n") + item.source + ";\nEND") == item.message);
}

NANOLIZE_TEST(malformed_texture_operands)
{
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\nTEX R0, f[TEX0], sampler[0], 2D;\nEND") ==
                   "Unsupported texture unit.");
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\nTEX R0, v[TEX0], sampler[0], 2D;\nEND") ==
                   "Unsupported source operand.");
    const Rejection cases[] = {
        {"texture[-1], CUBE", "Unsupported texture unit."},
        {"texture[2]x, 3D", "Unsupported texture unit suffix."},
        {"texture[0]", "Missing texture target."},
        {"texture[1], NotATarget  ", "Unsupported texture target: NotATarget"}
    };
    for (const auto& item : cases) {
        NANOLIZE_CHECK(parseError<CFPParser>(
            std::string("!!FP2.0\nTEX R0, f[TEX0], ") + item.source + ";\nEND") == item.message);
        NANOLIZE_CHECK(parseError<CVPParser>(
            std::string("!!VP2.0\nTEX R0, v[TEX0], ") + item.source + ";\nEND") == item.message);
    }
}

NANOLIZE_TEST(distinct_inputs_and_constants_in_one_instruction)
{
    for (const char* source : {"ADD R0, v[0], v[1]", "MAD R0, c[4], R0, c[5]"}) {
        NANOLIZE_CHECK((compileError<CVPParser, CCompilerVP>(
            std::string("!!VP2.0\n") + source + ";\nEND") ==
            "Vertex instruction uses distinct input or constant registers."));
    }
    NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            "!!FP2.0\nMAD R1, f[COL0], R1, f[COL1];\nEND") ==
            "Fragment instruction uses distinct input registers."));
    NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            "!!ARBfp1.0\nMUL R0, c[2], c[3];\nEND") ==
            "Fragment instruction uses distinct constant registers."));
    NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            "!!ARBfp1.0\n#const c[1] = 1 2 3 4\nADD R1, c[1], c[2];\nEND") ==
            "Fragment instruction uses distinct constant registers."));
}

NANOLIZE_TEST(vector_kill_cannot_replace_live_conditions_or_cross_control_flow)
{
    NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            "!!ARBfp1.0\nKIL R0;\nMOV result.color (NE.x), R1;\nEND") ==
            "Vector KIL would overwrite condition state used later."));
    NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            "!!FP2.0\nIF (EQ.x);\nMOV R0, f[COL0];\nENDIF;\nKIL R0;\nEND") ==
            "Vector KIL lowering requires straight-line fragment assembly."));
}

NANOLIZE_TEST(loop_and_repeat_need_immediate_byte_counts)
{
    for (const char* declaration : {"", "#const c[2] = -1\n", "#const c[2] = 256\n"}) {
        const std::string start = std::string("!!FP2.0\n") + declaration;
        NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            start + "REP c[2];\nENDREP;\nEND") ==
            "Input to REP must be immediate number 0-255."));
        NANOLIZE_CHECK((compileError<CFPParser, CCompilerFP>(
            start + "LOOP c[2];\nENDLOOP;\nEND") ==
            "Input to LOOP must be immediate number 0-255."));
    }
}
