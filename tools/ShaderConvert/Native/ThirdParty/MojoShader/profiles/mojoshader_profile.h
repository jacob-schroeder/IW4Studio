#pragma once
#include "../mojoshader_internal.h"
#if SUPPORT_PROFILE_SPIRV
#include "mojoshader_profile_spirv.h"
#endif

typedef struct ConstantsList {
    MOJOSHADER_constant constant;
    struct ConstantsList *next;
} ConstantsList;

typedef struct VariableList {
    MOJOSHADER_uniformType type;
    int index, count;
    ConstantsList *constant;
    int used, emit_position;
    struct VariableList *next;
} VariableList;

typedef struct RegisterList {
    RegisterType regtype;
    int regnum;
    MOJOSHADER_usage usage;
    unsigned index;
    int writemask, misc, written;
#if SUPPORT_PROFILE_SPIRV
    struct { uint32 iddecl; int is_ssa; } spirv;
#endif
    const VariableList *array;
    struct RegisterList *next;
} RegisterList;

typedef struct CtabData {
    int have_ctab, symbol_count;
    MOJOSHADER_symbol *symbols;
} CtabData;

typedef struct {
    const uint32 *token;
    int regnum, swizzle, swizzle_x, swizzle_y, swizzle_z, swizzle_w;
    SourceMod src_mod;
    RegisterType regtype;
    int relative;
    RegisterType relative_regtype;
    int relative_regnum, relative_component;
    const VariableList *relative_array;
} SourceArgInfo;

typedef struct Context Context;
typedef int (*args_function)(Context *);
typedef void (*emit_function)(Context *);
typedef emit_function emit_end, emit_phase, emit_finalize, state_function;
typedef void (*emit_start)(Context *, const char *);
typedef void (*emit_global)(Context *, RegisterType, int);
typedef void (*emit_array)(Context *, VariableList *);
typedef void (*emit_const_array)(Context *, const ConstantsList *, int, int);
typedef void (*emit_uniform)(Context *, RegisterType, int, const VariableList *);
typedef void (*emit_attribute)(Context *, RegisterType, int, MOJOSHADER_usage, int, int, int);
typedef void (*emit_sampler)(Context *, int, TextureType, int);
typedef const char *(*varname_function)(Context *, RegisterType, int);
typedef const char *(*const_array_varname_function)(Context *, int, int);

typedef struct Profile {
    const char *name;
    emit_start start_emitter;
    emit_end end_emitter;
    emit_phase phase_emitter;
    emit_global global_emitter;
    emit_array array_emitter;
    emit_const_array const_array_emitter;
    emit_uniform uniform_emitter;
    emit_sampler sampler_emitter;
    emit_attribute attribute_emitter;
    emit_finalize finalize_emitter;
    varname_function get_varname;
    const_array_varname_function get_const_array_varname;
} Profile;

struct Context {
    MOJOSHADER_malloc malloc;
    MOJOSHADER_free free;
    void *malloc_data;
    ErrorList *errors;
    int isfail, out_of_memory;

    const Profile *profile;
    const char *shader_type_str, *mainfn;
    MOJOSHADER_shaderType shader_type;
    int profileid, know_shader_size, current_position;
    const uint32 *orig_tokens, *tokens;
    uint32 tokencount, version_token;
    uint8 major_ver, minor_ver;
    const MOJOSHADER_swizzle *swizzles;
    const MOJOSHADER_samplerMap *samplermap;
    unsigned swizzles_count, samplermap_count;

    int instruction_count, coissue, predicated, centroid_allowed;
    uint32 instruction_controls, previous_opcode, dwords[4];
    DestArgInfo dest_arg;
    SourceArgInfo source_args[5], predicate_arg;

    RegisterList used_registers, defined_registers, attributes, uniforms, samplers;
    ConstantsList *constants;
    VariableList *variables;
    MOJOSHADER_preshader *preshader;
    CtabData ctab;
    int have_preshader, ignores_ctab, determined_constants_arrays;
    int have_relative_input_registers, have_multi_color_outputs;
    int attribute_count, constant_count, sampler_count, uniform_count;
    int uniform_float4_count, uniform_int4_count, uniform_bool_count;
    int uses_pointsize, uses_fog, need_max_float;

    int loops, reps, max_reps, cmps;
    int branch_labels_stack[32], branch_labels_stack_index, assigned_branch_labels;
    int scratch_registers, max_scratch_registers, assigned_vertex_attributes;
    int last_address_reg_component, arb1_wrote_position;
    int reset_texmpad, texm3x2pad_dst0, texm3x2pad_src0;
    int texm3x3pad_dst0, texm3x3pad_src0, texm3x3pad_dst1, texm3x3pad_src1;

    const char *endline;
    int endline_len, indent, indent_stack[3], output_stack_len;
    Buffer *output, *output_stack[3], *ignore;
    Buffer *preflight, *globals, *inputs, *outputs, *helpers, *subroutines;
    Buffer *mainline_intro, *mainline_arguments, *mainline_top, *mainline, *postflight;

    int glsl_generated_lit_helper, glsl_generated_texlod_setup, glsl_generated_texm3x3spec_helper;
#if SUPPORT_PROFILE_ARB1_NV
    int profile_supports_nv2, profile_supports_nv3, profile_supports_nv4;
#endif
#if SUPPORT_PROFILE_GLSL120
    int profile_supports_glsl120;
#endif
#if SUPPORT_PROFILE_GLSLES
    int profile_supports_glsles;
#endif
#if SUPPORT_PROFILE_GLSLES3
    int profile_supports_glsles3;
#endif
#if SUPPORT_PROFILE_SPIRV
    SpirvContext spirv;
    int branch_labels_patch_stack[32];
#endif
#if SUPPORT_PROFILE_GLSPIRV
    int profile_supports_glspirv;
#endif
#if SUPPORT_PROFILE_METAL
    int metal_need_header_common, metal_need_header_math, metal_need_header_relational;
    int metal_need_header_geometric, metal_need_header_graphics, metal_need_header_texture;
#endif
#if SUPPORT_PROFILE_HLSL
    char hlsl_outpos_name[16];
#endif
};

#if SUPPORT_PROFILE_ARB1_NV
#define support_nv2(c) ((c)->profile_supports_nv2)
#define support_nv3(c) ((c)->profile_supports_nv3)
#define support_nv4(c) ((c)->profile_supports_nv4)
#else
#define support_nv2(c) 0
#define support_nv3(c) 0
#define support_nv4(c) 0
#endif
#if SUPPORT_PROFILE_GLSL120
#define support_glsl120(c) ((c)->profile_supports_glsl120)
#else
#define support_glsl120(c) 0
#endif
#if SUPPORT_PROFILE_GLSLES3
#define support_glsles3(c) ((c)->profile_supports_glsles3)
#else
#define support_glsles3(c) 0
#endif
#if SUPPORT_PROFILE_GLSLES
#define support_glsles(c) ((c)->profile_supports_glsles || support_glsles3(c))
#else
#define support_glsles(c) 0
#endif

int shader_is_vertex(const Context *);
int shader_is_pixel(const Context *);
int shader_version_exactly(const Context *, const uint8, const uint8);
int shader_version_atleast(const Context *, const uint8, const uint8);
int shader_version_supported(const uint8, const uint8);
uint32 ver_ui32(const uint8, const uint8);

void *MOJOSHADERCALL MallocBridge(int, void *);
void MOJOSHADERCALL FreeBridge(void *, void *);
void *Malloc(Context *, const size_t);
void Free(Context *, void *);
char *StrDup(Context *, const char *);
int isfail(const Context *);
void out_of_memory(Context *);
void fail(Context *, const char *);
void failf(Context *, const char *, ...) ISPRINTF(2,3);

RegisterList *reglist_find(const RegisterList *, const RegisterType, const int);
RegisterList *reglist_insert(Context *, RegisterList *, const RegisterType, const int);
RegisterList *set_used_register(Context *, const RegisterType, const int, const int);
void set_defined_register(Context *, const RegisterType, const int);
int isscalar(Context *, const MOJOSHADER_shaderType, const RegisterType, const int);
int writemask_x(const int), writemask_y(const int), writemask_xy(const int);
int writemask_xyz(const int), writemask_xyzw(const int);
int replicate_swizzle(const int), no_swizzle(const int);
int vecsize_from_writemask(const int);
void set_dstarg_writemask(DestArgInfo *, const int);
static const char swizzle_channels[] = "xyzw";

int set_output(Context *, Buffer **);
void push_output(Context *, Buffer **);
void pop_output(Context *);
void output_blank_line(Context *);
void output_line(Context *, const char *, ...) ISPRINTF(2,3);
void floatstr(Context *, char *, size_t, float, int);
const char *get_D3D_register_string(Context *, RegisterType, int, char *, size_t);
const char *get_D3D_varname_in_buf(Context *, RegisterType, int, char *, const size_t);
const char *get_D3D_varname(Context *, RegisterType, int);

#if SUPPORT_PROFILE_BYTECODE
const char *get_BYTECODE_varname(Context *, RegisterType, int);
const char *get_BYTECODE_const_array_varname(Context *, int, int);
void emit_BYTECODE_start(Context *, const char *);
void emit_BYTECODE_end(Context *), emit_BYTECODE_phase(Context *), emit_BYTECODE_finalize(Context *);
void emit_BYTECODE_array(Context *, VariableList *);
void emit_BYTECODE_const_array(Context *, const ConstantsList *, int, int);
void emit_BYTECODE_global(Context *, RegisterType, int);
void emit_BYTECODE_uniform(Context *, RegisterType, int, const VariableList *);
void emit_BYTECODE_sampler(Context *, int, TextureType, int);
void emit_BYTECODE_attribute(Context *, RegisterType, int, MOJOSHADER_usage, int, int, int);
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define MOJOSHADER_UNIQUE_OPCODES
#define INSTRUCTION(op,...) void emit_BYTECODE_##op(Context *);
#define INSTRUCTION_STATE INSTRUCTION
#include "../mojoshader_internal.h"
#endif
