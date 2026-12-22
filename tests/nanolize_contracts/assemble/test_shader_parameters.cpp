#include "nanolize.h"

#include <cmath>
#include <stdexcept>
#include <string>

#include "vpparser.h"
#include "fpparser.h"
#include "compilervp.h"
#include "compilerfp.h"

namespace {

void checkBinding(const param& binding, const char* name, int type, int index,
                  int count, bool constant, bool internal)
{
    NANOLIZE_CHECK(binding.name == name);
    NANOLIZE_CHECK(binding.type == type);
    NANOLIZE_CHECK(binding.index == index);
    NANOLIZE_CHECK(binding.count == count);
    NANOLIZE_CHECK(binding.is_const == constant);
    NANOLIZE_CHECK(binding.is_internal == internal);
    NANOLIZE_CHECK(binding.values != nullptr);
}

void checkDefaults(const param& binding, int diagonal)
{
    for (int row = 0; row < binding.count; ++row) {
        for (int lane = 0; lane < 4; ++lane) {
            const float value = (lane == row && row < diagonal) ? 1.0f : 0.0f;
            NANOLIZE_CHECK(std::fabs(binding.values[row][lane] - value) < 1e-6f);
        }
    }
}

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

} // namespace

NANOLIZE_TEST(vertex_attribute_matrix_and_literal_bindings)
{
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse(
        "#var float4 position : $vin : POSITION\n"
        "!!ARBvp1.0\n"
        "#var float2 uv : $vin : TEXCOORD7\n"
        "#var float4x4 transform : c[4], 4\n"
        "#const c[255] = -3.25 0.1 2e-3\n"
        "DP4 result.position.x, v[0], c[4];\n"
        "MOV result.texcoord[0], v[15];\n"
        "ADD result.color, c[255], v[0];\n"
        "END") == 0);

    const auto parameters = parser.GetParameters();
    NANOLIZE_CHECK(parameters.size() == 4);
    auto entry = parameters.begin();
    checkBinding(*entry, "position", PARAM_FLOAT4, 0, 1, false, false);
    checkDefaults(*entry, 0);
    ++entry;
    checkBinding(*entry, "uv", PARAM_FLOAT2, 15, 1, false, false);
    ++entry;
    checkBinding(*entry, "transform", PARAM_FLOAT4x4, 4, 4, true, false);
    checkDefaults(*entry, 4);
    ++entry;
    checkBinding(*entry, "", PARAM_FLOAT4, 255, 1, true, true);
    const float expected[] = {-3.25f, 0.1f, 0.002f, 0.0f};
    for (int lane = 0; lane < 4; ++lane)
        NANOLIZE_CHECK(std::fabs(entry->values[0][lane] - expected[lane]) < 1e-6f);

    CCompilerVP compiler;
    compiler.Compile(&parser);
    const auto constants = compiler.GetConstRelocations();
    NANOLIZE_CHECK(constants.size() == 2);
    NANOLIZE_CHECK(constants.front().location == 0);
    NANOLIZE_CHECK(constants.front().target == 4);
    NANOLIZE_CHECK(constants.back().location == 2);
    NANOLIZE_CHECK(constants.back().target == 255);
}

NANOLIZE_TEST(fragment_named_sampler_and_external_array)
{
    CFPParser parser;
    NANOLIZE_CHECK(parser.Parse(
        "!!ARBfp1.0\n"
        "#var float2 uv : $vin : TEX3\n"
        "#var sampler2D albedo : texunit 6\n"
        "#var float4 weights : c[1], 255\n"
        "TEX R1, f[TEX3], texture[6], 2D;\n"
        "MAD result.color, R1, c[255], R1;\n"
        "END") == 0);
    const auto parameters = parser.GetParameters();
    NANOLIZE_CHECK(parameters.size() == 3);
    auto entry = parameters.begin();
    checkBinding(*entry, "uv", PARAM_FLOAT2, 7, 1, false, false);
    ++entry;
    checkBinding(*entry, "albedo", PARAM_SAMPLER2D, 6, 1, false, false);
    ++entry;
    checkBinding(*entry, "weights", PARAM_FLOAT4, 1, 255, true, false);
    checkDefaults(*entry, 0);

    CCompilerFP compiler;
    compiler.Compile(&parser);
    NANOLIZE_CHECK(compiler.GetTexcoords() == 8);
    NANOLIZE_CHECK(compiler.GetTexcoord2D() == 8);
    NANOLIZE_CHECK(compiler.GetTexcoord3D() == 0);
    NANOLIZE_CHECK(compiler.GetInstructionCount() == 3);
    const auto constants = compiler.GetConstRelocations();
    NANOLIZE_CHECK(constants.size() == 1);
    NANOLIZE_CHECK(constants.front().index == 255);
    NANOLIZE_CHECK(constants.front().offset == 2);
}

NANOLIZE_TEST(matrix_minimum_registers_and_extra_rows)
{
    CVPParser parser;
    NANOLIZE_CHECK(parser.Parse(
        "!!VP2.0\n"
        "#var float3x3 a : c[1], 3\n"
        "#var float4x3 b : c[4], 3\n"
        "#var float3x4 cmat : c[7], 4\n"
        "END") == 0);
    const auto matrices = parser.GetParameters();
    NANOLIZE_CHECK(matrices.size() == 3);
    auto entry = matrices.begin();
    checkBinding(*entry, "a", PARAM_FLOAT3x3, 1, 3, true, false);
    ++entry;
    checkBinding(*entry, "b", PARAM_FLOAT4x3, 4, 3, true, false);
    ++entry;
    checkBinding(*entry, "cmat", PARAM_FLOAT3x4, 7, 4, true, false);
    for (const auto& matrix : matrices)
        checkDefaults(matrix, 3);

    for (const char* type : {"float3x3", "float4x3", "float3x4"}) {
        NANOLIZE_CHECK(parseError<CVPParser>(std::string("!!VP2.0\n#var ") + type + " m : c[2], 2\nEND") ==
                       "Matrix parameter has too few registers.");
    }
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\n#var float4x4 m : c[3], 3\nEND") ==
                   "Matrix parameter has too few registers.");
}

NANOLIZE_TEST(rejects_incomplete_bindings_and_unrepresentable_counts)
{
    for (const char* count : {"0", "256"}) {
        NANOLIZE_CHECK(parseError<CFPParser>(std::string("!!FP2.0\n#var float4 x : c[0], ") + count + "\nEND") ==
                       "Shader parameter count does not fit the RSX constant record.");
    }
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\n#var\nEND") ==
                   "Incomplete parameter declaration.");
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\n#var float4\nEND") ==
                   "Missing parameter name.");
    NANOLIZE_CHECK(parseError<CVPParser>("!!VP2.0\n#var float4 pos : $vin\nEND") ==
                   "Missing input parameter binding.");
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\n#var sampler2D s : texunit\nEND") ==
                   "Missing texture parameter binding.");
    NANOLIZE_CHECK(parseError<CFPParser>("!!FP2.0\n#const\nEND") ==
                   "Incomplete constant declaration.");
}
