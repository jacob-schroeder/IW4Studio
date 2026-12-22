#include "nanolize.h"

#include <iomanip>
#include <sstream>
#include <string>

#include "vpparser.h"
#include "fpparser.h"
#include "compilervp.h"
#include "compilerfp.h"

namespace {

template <class Compiler>
void writeProgram(std::ostringstream& out, const Compiler& compiler)
{
    out << "registers " << compiler.GetNumRegs()
        << " inputs " << std::hex << compiler.GetInputMask()
        << " instructions " << std::dec << compiler.GetInstructionCount() << '\n';
    out << std::hex << std::setfill('0');
    for (int i = 0; i < compiler.GetInstructionCount(); ++i) {
        for (auto word : compiler.GetInstructions()[i].data)
            out << std::setw(8) << word << ' ';
        out << '\n';
    }
    out << std::dec;
}

std::string vertex(const char* assembly)
{
    CVPParser parser;
    CCompilerVP compiler;
    std::ostringstream out;
    out << "status " << parser.Parse(assembly) << '\n';
    compiler.Compile(&parser);
    out << "outputs " << std::hex << compiler.GetOutputMask() << std::dec << '\n';
    writeProgram(out, compiler);
    for (auto fixup : compiler.GetConstRelocations())
        out << "constant " << fixup.location << " -> " << fixup.target << '\n';
    for (auto fixup : compiler.GetBranchRelocations())
        out << "branch " << fixup.location << " -> " << fixup.target << '\n';
    return out.str();
}

std::string fragment(const char* assembly)
{
    CFPParser parser;
    CCompilerFP compiler;
    std::ostringstream out;
    out << "status " << parser.Parse(assembly) << '\n';
    compiler.Compile(&parser);
    out << "control " << std::hex << compiler.GetFPControl()
        << " texcoords " << compiler.GetTexcoords()
        << " 2d " << compiler.GetTexcoord2D()
        << " 3d " << compiler.GetTexcoord3D() << std::dec << '\n';
    writeProgram(out, compiler);
    for (auto fixup : compiler.GetConstRelocations())
        out << "constant " << fixup.index << " at " << fixup.offset << '\n';
    return out.str();
}

} // namespace

NANOLIZE_SCENARIO(vertex_tabs_crlf_comments_and_trailing_source)
{
    return vertex("ignored preamble\r\n!!ARBvp1.0\r\n"
                  "\t# a comment\r\n"
                  "\tMOV\tresult.position,\tv[POSITION]; BAD\r\n"
                  "END;\r\nMOV R32, v[16];\r\n");
}

NANOLIZE_SCENARIO(vertex_update_test_and_saturate)
{
    return vertex("!!ARBvp1.0\n"
                  "OPTION NV_vertex_program3;\n"
                  "TEMP R0, R1;\n"
                  "MOVC1 R0, v[2];\n"
                  "MOVC0_sat R1.yw(NE1.wz), -|R0.zx|;\n"
                  "ADD result.color.xyz (GE0.y), R0, -R1;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_repeated_input_and_constant_sources)
{
    return vertex("!!VP2.0\n"
                  "MUL R0, v[NRML].xyz, v[NRML].zxy;\n"
                  "MAD result.position, c[8].xxxx, R0, c[8].zw;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_clip_distances_fog_point_size_and_back_colors)
{
    return vertex("!!ARBvp1.0\n"
                  "MOV result.fogcoord.x, vertex.fogcoord.x;\n"
                  "MOV result.pointsize, vertex.weight;\n"
                  "MOV result.clip[0], v[0].x;\n"
                  "MOV result.clip[2], v[0].y;\n"
                  "MOV result.clip[3], v[0].z;\n"
                  "MOV result.clip[5], v[0].w;\n"
                  "MOV result.color.back.primary, vertex.color.primary;\n"
                  "MOV result.color.back.secondary, vertex.color.secondary;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_address_registers_and_indexed_attributes)
{
    return vertex("!!ARBvp1.0\n"
                  "ADDRESS A0, A1;\n"
                  "ARL A0.x, vertex.attrib[1].x;\n"
                  "ARL A1.y, vertex.attrib[13].w;\n"
                  "MOV o[TEX0], v[TEX7];\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_absolute_subtract_and_interpolation)
{
    return vertex("!!VP2.0\n"
                  "ABS R0, -v[NRML].xzyw;\n"
                  "SUB R1, R0, -c[0];\n"
                  "LRP_SAT o[COL1].xyz, R0.w, R1, v[COL1];\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_scalar_reciprocal_square_root_and_trigonometry)
{
    return vertex("!!ARBvp1.0\n"
                  "DP3 R0.x, v[NRML], v[NRML];\n"
                  "RSQ R0.y, |R0.x|;\n"
                  "SIN R0.z, R0.y;\n"
                  "COS R0.w, R0.y;\n"
                  "RCP result.position, R0.w;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_texture_coordinates_of_different_widths)
{
    return vertex("!!ARBvp1.0\n"
                  "#var float s : $vin : TEXCOORD0\n"
                  "#var float2 st : $vin : TEXCOORD1\n"
                  "#var float3 str : $vin : TEXCOORD2\n"
                  "TEX R0, v[TEX0], texture[0], 1D;\n"
                  "TEX R1, v[TEX1], texture[1], 2D;\n"
                  "TEX R2, v[TEX2], texture[2], 3D;\n"
                  "MAD result.position, R0, R1, R2;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_parse_twice_with_two_headers)
{
    CVPParser parser;
    std::ostringstream out;
    out << parser.Parse("!!VP2.0\nMOV R1, v[WHGT];\nEND") << '\n';
    out << parser.Parse("!!ARBvp1.0\nMOV result.color, R1;\nEND") << '\n';
    CCompilerVP compiler;
    compiler.Compile(&parser);
    writeProgram(out, compiler);
    out << "outputs " << compiler.GetOutputMask();
    return out.str();
}

NANOLIZE_SCENARIO(vertex_last_constant_register_and_branch_to_final_move)
{
    return vertex("!!ARBvp1.0\n"
                  "#const c[467] = 0.5 1 2 3\n"
                  "MOV R0, v[0];\n"
                  "BRA done (FL);\n"
                  "MIN R0, R0, c[467];\n"
                  "MAX R0, R0, c[0];\n"
                  "FLR R1, R0;\n"
                  "FRC R0, R0;\n"
                  "MUL R0, R0, c[467].z;\n"
                  "ADD R0, R0, R1;\n"
                  "done:\n"
                  "MOV result.position, R0;\n"
                  "END");
}

NANOLIZE_SCENARIO(vertex_compare_masks_and_scalar_exponents)
{
    return vertex("!!VP2.0\n"
                  "SLT R0, v[POSITION], c[3];\n"
                  "SGE R1, v[POSITION], c[4];\n"
                  "MUL R2, R0, R1;\n"
                  "LG2 R3.x, R2.w;\n"
                  "EX2 o[FOGC].x, R3.x;\n"
                  "MOV o[HPOS], v[POSITION];\n"
                  "END");
}

NANOLIZE_SCENARIO(fragment_short_output_alias_and_half_temporary)
{
    return fragment("!!ARBfp1.0\n"
                    "SHORT OUTPUT tint = result.color;\n"
                    "TEMP H0, R0;\n"
                    "MOVH H0, f[COL1];\n"
                    "MOV R0, fragment.fogcoord;\n"
                    "MULH_SAT tint.xyz, H0.zyx, R0.x;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_indexed_output_aliases_with_common_prefix)
{
    return fragment("!!FP2.0\n"
                    "OUTPUT target = result.color;\n"
                    "OUTPUT target1 = result.color[1];\n"
                    "MOV target.xyz, f[COL0];\n"
                    "MOV target1.w, f[COL1].x;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_undeclared_texcoord_arithmetic)
{
    return fragment("!!ARBfp1.0\n"
                    "MUL R1.xy, f[fragment.texcoord[2]], c[3].xy;\n"
                    "DP3 R2.x, R1, fragment.texcoord[0].zxy;\n"
                    "MOV result.color, R2.x;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_repeated_constants_share_instruction_data)
{
    return fragment("!!ARBfp1.0\n"
                    "#const c[0] = 0.25 -1 2 4\n"
                    "MAD R1, c[0].x, c[0].y, c[0].z;\n"
                    "MAD result.color, c[3].yx, R1, c[3].w;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_conditional_discard_and_vector_kill_with_fixed_conditions)
{
    return fragment("!!FP2.0\n"
                    "KIL (NE.y);\n"
                    "KIL -|fragment.color.w|;\n"
                    "KIL FL;\n"
                    "MOV result.color(TR), fragment.color;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_saturated_compare_and_interpolation)
{
    return fragment("!!ARBfp1.0\n"
                    "CMP_SAT R0.xyz, f[fragment.facing], c[1], c[2];\n"
                    "LRP result.color, R0.x, R0, f[COL0];\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_nested_conditionals_with_inline_constant)
{
    return fragment("!!FP2.0\n"
                    "OPTION NV_fragment_program2;\n"
                    "MOVC RC, f[COL0];\n"
                    "IF (GE.x);\n"
                    "IF (NE.y);\n"
                    "MOV R2, c[5];\n"
                    "ENDIF;\n"
                    "ELSE;\n"
                    "MOV R2, fragment.color.secondary;\n"
                    "ENDIF;\n"
                    "MOV result.color, R2;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_zero_repeats_and_maximum_loop)
{
    return fragment("!!FP2.0\n"
                    "#const c[1] = 0 1 2 0\n"
                    "#const c[2] = 255 3 4 0\n"
                    "LOOP c[2];\n"
                    "REP c[1];\n"
                    "ADD R2, R2, c[3];\n"
                    "ENDREP;\n"
                    "BRK (EQ.z);\n"
                    "ENDLOOP;\n"
                    "MOV o[COLR], R2;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_maximum_repeats_and_zero_loop)
{
    return fragment("!!FP2.0\n"
                    "#const c[0] = 0\n"
                    "#const c[1] = 255\n"
                    "REP c[1];\n"
                    "MUL R1, R1, R1;\n"
                    "ENDREP;\n"
                    "LOOP c[0];\n"
                    "MOV R1, f[COL0];\n"
                    "ENDLOOP;\n"
                    "MOV result.color, R1;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_derivatives_with_low_and_high_component_masks)
{
    return fragment("!!ARBfp1.0\n"
                    "DDX R1.xy, f[TEX0];\n"
                    "DDY R1.zw, f[TEX1];\n"
                    "DDX_SAT R2, R1;\n"
                    "DDY R2.xy, R1;\n"
                    "MOV result.color, R2;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_biased_and_projected_samples)
{
    return fragment("!!ARBfp1.0\n"
                    "TXB R0, f[TEX3], texture[3], cube  ;\n"
                    "TXP R1, f[TEX4], texture[7], SHADOW2D;\n"
                    "SUB result.color, R0, |R1|;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_texture_unit_sixteen_between_moves)
{
    return fragment("!!FP2.0\n"
                    "MOV R1, f[COL0];\n"
                    "TEX R1, f[TEX0], texture[16], 2D;\n"
                    "MOV result.color, R1;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_power_and_half_packing)
{
    return fragment("!!FP2.0\n"
                    "POW R2, f[COL0].x, c[29].y;\n"
                    "PK2H R3, R2.xy;\n"
                    "UP2H result.color, R3.x;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_precision_condition_updates_and_swizzles)
{
    return fragment("!!ARBfp1.0\n"
                    "MOVXC_SAT R1, -|fragment.position.zy|;\n"
                    "MULR R1.xy(GT.z), +R1.x, f[COL0].w;\n"
                    "ABS result.color, -R1;\n"
                    "END;\n"
                    "INVALID;\n");
}

NANOLIZE_SCENARIO(fragment_half_temporary_overlaps_full_color_output)
{
    return fragment("!!ARBfp1.0\n"
                    "TEMP H0, H1;\n"
                    "MOVH H0, f[COL0];\n"
                    "MULH H1, H0, H0;\n"
                    "ADD result.color, H1, H0;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_normal_and_specular_lighting)
{
    return fragment("!!ARBfp1.0\n"
                    "NRM R1.xyz, f[TEX1];\n"
                    "DP3_SAT R2.x, R1, c[3];\n"
                    "RSQ R2.y, |R2.x|;\n"
                    "MIN R3, c[6], R2.y;\n"
                    "MAX result.color, R3, R2.x;\n"
                    "END");
}

NANOLIZE_SCENARIO(fragment_vector_kill_on_external_constant)
{
    return fragment("!!ARBfp1.0\nKIL c[0].zw;\nMOV result.color, f[COL0];\nEND");
}

NANOLIZE_SCENARIO(vertex_address_relative_constant)
{
    return vertex("!!ARBvp1.0\nADDRESS A0;\nARL A0.x, v[1].x;\nMOV result.position, c[A0];\nEND");
}

NANOLIZE_SCENARIO(vertex_explicit_lod_sample)
{
    return vertex("!!VP2.0\nTXL R0, v[TEX0], texture[3], 2D;\nEND");
}

NANOLIZE_SCENARIO(fragment_texture_with_explicit_gradients)
{
    return fragment("!!FP2.0\nTXD R0, f[TEX0], R1, R2, texture[0], 2D;\nEND");
}

NANOLIZE_SCENARIO(fragment_lighting_without_declared_constants)
{
    return fragment("!!FP2.0\nLIT result.color, f[COL0];\nEND");
}

NANOLIZE_SCENARIO(fragment_invalid_output_alias_suffix)
{
    return fragment("!!ARBfp1.0\nOUTPUT out = result.color;\nMOV outlier, f[COL0];\nEND");
}
