#define __MOJOSHADER_INTERNAL__ 1
#include "profiles/mojoshader_profile.h"
#include "metadata.h"

int MOJOSHADER_version(void) { return MOJOSHADER_VERSION; }
const char *MOJOSHADER_changeset(void) { return MOJOSHADER_CHANGESET; }

static int profile_info(const char *name, const char **base)
{
    static const struct { const char *name, *base; int model; } variants[] = {
        {"arb1", "arb1", 2}, {"nv2", "arb1", 2}, {"nv3", "arb1", 2}, {"nv4", "arb1", 3},
        {"glsl120", "glsl", 3}, {"glsles", "glsl", 3}, {"glsles3", "glsl", -1},
        {"glspirv", "spirv", 3}
    };
    for (unsigned i = 0; i < STATICARRAYLEN(variants); ++i) {
        if (strcmp(variants[i].name, name)) continue;
        *base = variants[i].base;
        return variants[i].model;
    }
    *base = name;
    static const char *const standard[] = {"d3d", "bytecode", "hlsl", "glsl", "metal", "spirv"};
    for (unsigned i = 0; i < STATICARRAYLEN(standard); ++i)
        if (!strcmp(name, standard[i])) return 3;
    return -1;
}

int MOJOSHADER_maxShaderModel(const char *profile)
{
    const char *base;
    return profile ? profile_info(profile, &base) : -1;
}

#if !(SUPPORT_PROFILE_BYTECODE || SUPPORT_PROFILE_D3D || SUPPORT_PROFILE_GLSL || \
      SUPPORT_PROFILE_ARB1 || SUPPORT_PROFILE_HLSL || SUPPORT_PROFILE_SPIRV || SUPPORT_PROFILE_METAL)
#error No profiles are supported. Fix your build.
#endif

#define ENABLE(fn,p,arg) fn(p,arg)
#define OMIT(fn,p,arg)
#if SUPPORT_PROFILE_D3D
#define USE_D3D ENABLE
#else
#define USE_D3D OMIT
#endif
#if SUPPORT_PROFILE_BYTECODE
#define USE_BYTECODE ENABLE
#else
#define USE_BYTECODE OMIT
#endif
#if SUPPORT_PROFILE_HLSL
#define USE_HLSL ENABLE
#else
#define USE_HLSL OMIT
#endif
#if SUPPORT_PROFILE_GLSL
#define USE_GLSL ENABLE
#else
#define USE_GLSL OMIT
#endif
#if SUPPORT_PROFILE_ARB1
#define USE_ARB1 ENABLE
#else
#define USE_ARB1 OMIT
#endif
#if SUPPORT_PROFILE_METAL
#define USE_METAL ENABLE
#else
#define USE_METAL OMIT
#endif
#if SUPPORT_PROFILE_SPIRV
#define USE_SPIRV ENABLE
#else
#define USE_SPIRV OMIT
#endif
#define BACKENDS(fn,arg) \
    USE_D3D(fn,D3D,arg) USE_BYTECODE(fn,BYTECODE,arg) USE_HLSL(fn,HLSL,arg) \
    USE_GLSL(fn,GLSL,arg) USE_ARB1(fn,ARB1,arg) USE_METAL(fn,METAL,arg) USE_SPIRV(fn,SPIRV,arg)

#define PROTOTYPES(p,unused) \
    const char *get_##p##_varname(Context *, RegisterType, int); \
    const char *get_##p##_const_array_varname(Context *, int, int); \
    void emit_##p##_start(Context *, const char *); \
    void emit_##p##_end(Context *), emit_##p##_phase(Context *), emit_##p##_finalize(Context *); \
    void emit_##p##_global(Context *, RegisterType, int); \
    void emit_##p##_uniform(Context *, RegisterType, int, const VariableList *); \
    void emit_##p##_array(Context *, VariableList *); \
    void emit_##p##_const_array(Context *, const ConstantsList *, int, int); \
    void emit_##p##_attribute(Context *, RegisterType, int, MOJOSHADER_usage, int, int, int); \
    void emit_##p##_sampler(Context *, int, TextureType, int);
BACKENDS(PROTOTYPES,0)

#define EMIT_DECL(p,op) void emit_##p##_##op(Context *);
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define MOJOSHADER_UNIQUE_OPCODES
#define INSTRUCTION(op,...) BACKENDS(EMIT_DECL,op)
#define INSTRUCTION_STATE INSTRUCTION
#include "mojoshader_internal.h"

#define PROFILE_ROW(p,unused) { MOJOSHADER_PROFILE_##p, \
    emit_##p##_start, emit_##p##_end, emit_##p##_phase, emit_##p##_global, \
    emit_##p##_array, emit_##p##_const_array, emit_##p##_uniform, emit_##p##_sampler, \
    emit_##p##_attribute, emit_##p##_finalize, get_##p##_varname, get_##p##_const_array_varname },
static const Profile backends[] = { BACKENDS(PROFILE_ROW,0) };

#define EMIT_REF(p,op) emit_##p##_##op,
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define INSTRUCTION(op,...) { BACKENDS(EMIT_REF,op) },
#define INSTRUCTION_STATE INSTRUCTION
static const emit_function dispatch[][STATICARRAYLEN(backends)] = {
#include "mojoshader_internal.h"
};

static void choose_profile(Context *c, const char *requested)
{
    if (!requested) {
        fail(c, "Profile name is NULL");
        return;
    }
    const char *base;
    profile_info(requested, &base);
    for (unsigned i = 0; i < STATICARRAYLEN(backends); ++i) {
        if (strcmp(backends[i].name, base)) continue;
        c->profileid = i;
        c->profile = backends + i;
        return;
    }
    failf(c, "Profile '%s' is unknown or unsupported", requested);
}

static void reset_pads(Context *c)
{
    c->texm3x3pad_dst0 = c->texm3x3pad_src0 = -1;
    c->texm3x3pad_dst1 = c->texm3x3pad_src1 = -1;
    c->texm3x2pad_dst0 = c->texm3x2pad_src0 = -1;
    c->reset_texmpad = 0;
}

static void adjust_token_position(Context *c, int words)
{
    c->tokens += words;
    c->tokencount -= words;
    c->current_position = (int)((unsigned)c->current_position + 4u * words);
}

#include "instructions.h"

static int is_output(RegisterType bank)
{
    return bank == REG_TYPE_ATTROUT || bank == REG_TYPE_COLOROUT ||
           bank == REG_TYPE_RASTOUT || bank == REG_TYPE_OUTPUT || bank == REG_TYPE_DEPTHOUT;
}

static MOJOSHADER_usage output_usage(RegisterType bank, int n)
{
    static const MOJOSHADER_usage raster[] = {
        MOJOSHADER_USAGE_POSITION, MOJOSHADER_USAGE_FOG, MOJOSHADER_USAGE_POINTSIZE
    };
    if (bank == REG_TYPE_RASTOUT)
        return (unsigned)n < STATICARRAYLEN(raster) ? raster[n] : MOJOSHADER_USAGE_UNKNOWN;
    if (bank == REG_TYPE_OUTPUT) return MOJOSHADER_USAGE_TEXCOORD;
    if (bank == REG_TYPE_DEPTHOUT) return MOJOSHADER_USAGE_DEPTH;
    return MOJOSHADER_USAGE_COLOR;
}

static MOJOSHADER_uniformType uniform_type(RegisterType bank)
{
    switch (bank) {
        case REG_TYPE_CONST: return MOJOSHADER_UNIFORM_FLOAT;
        case REG_TYPE_CONSTINT: return MOJOSHADER_UNIFORM_INT;
        case REG_TYPE_CONSTBOOL: return MOJOSHADER_UNIFORM_BOOL;
        default: return MOJOSHADER_UNIFORM_UNKNOWN;
    }
}

static void emit_declarations(Context *c)
{
    const Profile *p = c->profile;
    determine_constants_arrays(c);
    RegisterList **tail = &c->uniforms.next;
    for (RegisterList **slot = &c->used_registers.next; *slot; ) {
        RegisterList *r = *slot;
        RegisterType bank = r->regtype;
        int n = r->regnum;
        if (!reglist_find(&c->defined_registers, bank, n)) {
            if (uniform_type(bank) != MOJOSHADER_UNIFORM_UNKNOWN) {
                *slot = r->next;
                *tail = r;
                tail = &r->next;
                *tail = NULL;
                continue;
            }
            if (is_output(bank)) {
                if (shader_is_vertex(c) && shader_version_atleast(c, 3, 0)) {
                    fail(c, "vs_3 can't use output registers without declaring them first.");
                    return;
                }
                add_attribute_register(c, bank, n, output_usage(bank, n), n, 15, 0);
            } else if (bank == REG_TYPE_ADDRESS || bank == REG_TYPE_PREDICATE ||
                       bank == REG_TYPE_TEMP || bank == REG_TYPE_LOOP || bank == REG_TYPE_LABEL) {
                p->global_emitter(c, bank, n);
            } else {
                MOJOSHADER_usage usage = MOJOSHADER_USAGE_UNKNOWN;
                int index = n;
                if (bank == REG_TYPE_INPUT && !shader_version_atleast(c, 2, 0)) {
                    if (shader_is_vertex(c)) shader_model_1_input_usage(n, &usage, &index);
                    else usage = MOJOSHADER_USAGE_COLOR;
                }
                if (usage != MOJOSHADER_USAGE_UNKNOWN)
                    add_attribute_register(c, bank, n, usage, index, 15, 0);
                else fail(c, "BUG: we used a register we don't know how to define.");
            }
        }
        slot = &r->next;
    }

    for (VariableList *v = c->variables; v; v = v->next) {
        if (!v->used) continue;
        ++c->uniform_count;
        if (v->constant) p->const_array_emitter(c, v->constant, v->index, v->count);
        else {
            p->array_emitter(c, v);
            c->uniform_float4_count += v->count;
        }
    }
    for (RegisterList *r = c->uniforms.next; r; r = r->next) {
        if (r->regtype == REG_TYPE_CONST) {
            for (VariableList *v = c->variables; v; v = v->next)
                if (v->used && (unsigned)(r->regnum - v->index) < (unsigned)v->count) {
                    r->array = v;
                    break;
                }
        }
        p->uniform_emitter(c, r->regtype, r->regnum, r->array);
        if (!r->array) {
            if (r->regtype == REG_TYPE_CONST) ++c->uniform_float4_count;
            else if (r->regtype == REG_TYPE_CONSTINT) ++c->uniform_int4_count;
            else ++c->uniform_bool_count;
            ++c->uniform_count;
        }
    }
    for (RegisterList *r = c->samplers.next; r; r = r->next) {
        ++c->sampler_count;
        p->sampler_emitter(c, r->regnum, (TextureType)r->index, !!r->misc);
    }
    for (RegisterList *r = c->attributes.next; r; r = r->next) {
        ++c->attribute_count;
        p->attribute_emitter(c, r->regtype, r->regnum, r->usage, r->index, r->writemask, r->misc);
    }
}

static int read_command(Context *c)
{
    uint32 word = le32(c->tokens);
    if ((word & 65535) == 0xfffe) return parse_comment(c);
    if (word == 0xffff) {
        if (!c->know_shader_size) c->tokencount = 1;
        if (c->tokencount == 1) c->profile->end_emitter(c);
        else fail(c, "end token before end of stream");
    } else if (word == 0xfffd) {
        if (shader_is_pixel(c) && shader_version_exactly(c, 1, 4)) c->profile->phase_emitter(c);
        else fail(c, "phase token only available in 1.4 pixel shaders");
    } else {
        int size = parse_instruction_token(c);
        if (size) return size;
        failf(c, "unknown token (0x%x)", SWAP32(word));
    }
    return 1;
}

static void translate(Context *c, const char *name)
{
    for (unsigned i = 0; i < c->swizzles_count; ++i) {
        const uint8 *s = c->swizzles[i].swizzles;
        if ((s[0] | s[1] | s[2] | s[3]) > 3) {
            fail(c, "invalid swizzle");
            break;
        }
    }
    c->current_position = 0;
    if (!c->tokencount || !c->tokens) {
        fail(c, "Expected version token, got none at all.");
        return;
    }
    uint32 version = c->version_token = le32(c->tokens);
    switch (version >> 16) {
        case 0xfffe: c->shader_type_str = "vs"; c->shader_type = MOJOSHADER_TYPE_VERTEX; break;
        case 0xffff: c->shader_type_str = "ps"; c->shader_type = MOJOSHADER_TYPE_PIXEL; break;
        default: fail(c, "Unsupported shader type or not a shader at all"); return;
    }
    c->major_ver = (uint8)(version >> 8);
    c->minor_ver = (uint8)version;
    if (!shader_version_supported(c->major_ver, c->minor_ver))
        failf(c, "Shader Model %u.%u is currently unsupported.", (unsigned)c->major_ver, (unsigned)c->minor_ver);
    if (!c->isfail) c->profile->start_emitter(c, name);
    adjust_token_position(c, 1);

    int failed = 0;
    while (c->tokencount && !c->out_of_memory) {
        // Resume at the next instruction so independent errors retain their byte positions.
        failed |= c->isfail;
        c->isfail = 0;
        if (!c->know_shader_size) c->tokencount = UINT32_MAX;
        unsigned n = read_command(c);
        if (!n || n > c->tokencount) {
            fail(c, "Corrupted or truncated shader");
            break;
        }
        adjust_token_position(c, n);
    }
    c->current_position = MOJOSHADER_POSITION_AFTER;
    if (shader_is_pixel(c) && c->major_ver < 2) {
        RegisterList *r = reglist_find(&c->used_registers, REG_TYPE_TEMP, 0);
        if (!r || !r->written) fail(c, "r0 (pixel shader 1.x color output) never written to");
    }
    if (!failed && !c->out_of_memory) emit_declarations(c);
    c->isfail |= failed;
    if (!c->isfail) c->profile->finalize_emitter(c);
}

static void release_product(const MOJOSHADER_parseData *r, MOJOSHADER_free release, void *d)
{
#define RELEASE_NAMES(field,count) do { \
    for (int i = 0; i < r->count; ++i) release((void *)r->field[i].name, d); \
    release(r->field, d); \
} while (0)
    RELEASE_NAMES(samplers, sampler_count);
    RELEASE_NAMES(uniforms, uniform_count);
    RELEASE_NAMES(attributes, attribute_count);
    RELEASE_NAMES(outputs, output_count);
#undef RELEASE_NAMES
    release(r->swizzles, d);
    release(r->constants, d);
    release((void *)r->output, d);
    release((void *)r->mainfn, d);
    MOJOSHADER_freePreshader(r->preshader);
    free_symbols(release, d, r->symbols, r->symbol_count);
}

void MOJOSHADER_freeParseData(const MOJOSHADER_parseData *data)
{
    if (!data || data == &MOJOSHADER_out_of_mem_data) return;
    MOJOSHADER_free release = data->free ? data->free : MOJOSHADER_internal_free;
    void *d = data->malloc_data;
    release_product(data, release, d);
    for (int i = data->error_count; i > 0; --i) {
        MOJOSHADER_error e = data->errors[i - 1];
        release((void *)e.filename, d);
        release((void *)e.error, d);
    }
    release(data->errors, d);
    release((void *)data, d);
}

static void *records(Context *c, unsigned n, size_t stride)
{
    if (n > INT_MAX / stride) {
        out_of_memory(c);
        return NULL;
    }
    return cleared(c, n * stride);
}

static void reflect(Context *c, MOJOSHADER_parseData *r)
{
    const Profile *p = c->profile;
    r->constants = (MOJOSHADER_constant *)records(c, c->constant_count, sizeof *r->constants);
    if (!r->constants) return;
    for (ConstantsList *k = c->constants; k; k = k->next)
        r->constants[r->constant_count++] = k->constant;
    if (r->constant_count != c->constant_count)
        fail(c, "BUG: mismatched constant list and count");

    r->uniforms = (MOJOSHADER_uniform *)records(c, c->uniform_count, sizeof *r->uniforms);
    if (!r->uniforms) return;
    for (VariableList *v = c->variables; v; v = v->next) {
        if (!v->used) continue;
        const char *name = p->get_const_array_varname(c, v->index, v->count);
        if (name) {
            MOJOSHADER_uniform array = {
                MOJOSHADER_UNIFORM_FLOAT, v->index, v->count, v->constant != NULL, name
            };
            r->uniforms[r->uniform_count++] = array;
        }
    }
    for (RegisterList *u = c->uniforms.next; u; u = u->next) {
        if (u->array) continue;
        MOJOSHADER_uniform *dest = r->uniforms + r->uniform_count++;
        dest->index = u->regnum;
        dest->type = uniform_type(u->regtype);
        if (dest->type == MOJOSHADER_UNIFORM_UNKNOWN) fail(c, "unknown uniform datatype");
        dest->name = p->get_varname(c, u->regtype, u->regnum);
    }
    if (r->uniform_count != c->uniform_count)
        fail(c, "BUG: mismatched uniform list and count");

    if (c->attribute_count) {
        r->attributes = (MOJOSHADER_attribute *)records(c, c->attribute_count, sizeof *r->attributes);
        r->outputs = (MOJOSHADER_attribute *)records(c, c->attribute_count, sizeof *r->outputs);
        if (c->isfail) return;
        for (RegisterList *a = c->attributes.next; a; a = a->next) {
            MOJOSHADER_attribute *dest = is_output(a->regtype)
                ? r->outputs + r->output_count++ : r->attributes + r->attribute_count++;
            dest->index = a->index;
            dest->usage = a->usage;
            dest->name = p->get_varname(c, a->regtype, a->regnum);
        }
        if (r->attribute_count + r->output_count != c->attribute_count)
            fail(c, "BUG: mismatched attribute list and count");
    }
    r->samplers = (MOJOSHADER_sampler *)records(c, c->sampler_count, sizeof *r->samplers);
    if (!r->samplers) return;
    for (RegisterList *s = c->samplers.next; s; s = s->next) {
        MOJOSHADER_sampler *dest = r->samplers + r->sampler_count++;
        dest->index = s->regnum;
        dest->texbem = !!s->misc;
        dest->type = (MOJOSHADER_samplerType)(s->index - TEXTURE_TYPE_2D);
        dest->name = p->get_varname(c, s->regtype, s->regnum);
    }
    if (r->sampler_count != c->sampler_count)
        fail(c, "BUG: mismatched sampler list and count");
    if (c->swizzles_count) {
        size_t bytes = sizeof *r->swizzles * c->swizzles_count;
        r->swizzles = (MOJOSHADER_swizzle *)Malloc(c, bytes);
        if (!r->swizzles) return;
        memcpy(r->swizzles, c->swizzles, bytes);
        r->swizzle_count = c->swizzles_count;
    }
}

#if SUPPORT_PROFILE_SPIRV
#include <spirv/spirv.h>

static SpirvPatchTable *spirv_tail(const MOJOSHADER_parseData *r)
{
    return (SpirvPatchTable *)(r->output + r->output_len - sizeof(SpirvPatchTable));
}

static void bind_locations(MOJOSHADER_parseData *r)
{
    if (strcmp(r->profile, "spirv") && strcmp(r->profile, "glspirv")) return;
    SpirvPatchTable *t = spirv_tail(r);
    SpirvPatchEntry bindings[] = { t->vpflip, t->array_vec4, t->array_ivec4, t->array_bool };
    uint32 *binary = (uint32 *)r->output;
    for (unsigned i = 0; i < 4 + STATICARRAYLEN(t->samplers); ++i) {
        SpirvPatchEntry pair = i < 4 ? bindings[i] : t->samplers[i - 4];
        if (pair.offset) binary[pair.offset] = pair.location;
    }
}
#endif

int MOJOSHADER_linkSPIRVShaders(const MOJOSHADER_parseData *vertex_spirv,
                                const MOJOSHADER_parseData *pixel_spirv,
                                const MOJOSHADER_vertexAttribute *vertexAttributes,
                                const int vertexAttributeCount)
{
#if SUPPORT_PROFILE_SPIRV
    SpirvPatchTable *t = spirv_tail(vertex_spirv);
    uint32 *code = (uint32 *)vertex_spirv->output;
    for (int i = 0; i < vertexAttributeCount; ++i) {
        MOJOSHADER_vertexAttribute a = vertexAttributes[i];
        unsigned row = a.usage, col = a.usageIndex;
        if (row >= MOJOSHADER_USAGE_TOTAL || col >= 16) continue;
        unsigned slot = t->attrib_type_offsets[row][col];
        if (!slot) continue;
        int bytes = a.vertexElementFormat == MOJOSHADER_VERTEXELEMENTFORMAT_BYTE4;
        int shorts = a.vertexElementFormat == MOJOSHADER_VERTEXELEMENTFORMAT_SHORT2 ||
                     a.vertexElementFormat == MOJOSHADER_VERTEXELEMENTFORMAT_SHORT4;
        code[slot] = bytes ? t->tid_uvec4_p : shorts ? t->tid_ivec4_p : t->tid_vec4_p;
        uint32 type = bytes ? t->tid_uvec4 : shorts ? t->tid_ivec4 : t->tid_vec4;
        uint32 op = bytes ? SpvOpConvertUToF : shorts ? SpvOpConvertSToF : SpvOpCopyObject;
        for (unsigned k = 0; k < t->attrib_type_load_offsets[row][col].num_loads; ++k) {
            unsigned id = t->attrib_type_load_offsets[row][col].load_types[k];
            unsigned index = t->attrib_type_load_offsets[row][col].load_opcodes[k];
            if (id) code[id] = type;
            if (index) code[index] = (code[index] & 0xffff0000) + op;
        }
    }
    MOJOSHADER_spirv_link_attributes(vertex_spirv, pixel_spirv, 0);
    return sizeof *t;
#else
    (void)vertex_spirv; (void)pixel_spirv; (void)vertexAttributes; (void)vertexAttributeCount;
    return 0;
#endif
}

static const MOJOSHADER_parseData *assemble_result(Context *c, Buffer **sections, size_t count)
{
    if (c->out_of_memory) return &MOJOSHADER_out_of_mem_data;
    MOJOSHADER_parseData *r = (MOJOSHADER_parseData *)cleared(c, sizeof *r);
    if (!r) return &MOJOSHADER_out_of_mem_data;
    if (!c->isfail) {
        size_t length;
        r->output = buffer_merge(sections, count, &length);
        if (!r->output) out_of_memory(c);
        else {
            r->output_len = (int)length;
            reflect(c, r);
        }
        if (c->isfail) {
            release_product(r, c->free, c->malloc_data);
            memset(r, 0, sizeof *r);
        } else {
            r->instruction_count = c->instruction_count;
            r->major_ver = c->major_ver;
            r->minor_ver = c->minor_ver;
            r->shader_type = c->shader_type;
            r->profile = c->profile->name;
            r->mainfn = c->mainfn;
            r->preshader = c->preshader;
            r->symbols = c->ctab.symbols;
            r->symbol_count = c->ctab.symbol_count;
            c->ctab.symbols = NULL;
            c->ctab.symbol_count = 0;
            c->preshader = NULL;
            c->mainfn = NULL;
#if SUPPORT_PROFILE_SPIRV
            bind_locations(r);
#endif
        }
    }
    r->malloc_data = c->malloc_data;
    if (c->malloc != MOJOSHADER_internal_malloc) r->malloc = c->malloc;
    if (c->free != MOJOSHADER_internal_free) r->free = c->free;
    if (!c->out_of_memory) {
        int errors = errorlist_count(c->errors);
        r->errors = errorlist_flatten(c->errors);
        if (r->errors) r->error_count = errors;
    }
    if (!c->out_of_memory) return r;
    MOJOSHADER_freeParseData(r);
    return &MOJOSHADER_out_of_mem_data;
}

static const MOJOSHADER_parseData *finish(Context *c)
{
    Buffer *parts[] = {
        c->preflight, c->globals, c->inputs, c->outputs, c->helpers, c->subroutines,
        c->mainline_intro, c->mainline_arguments, c->mainline_top, c->mainline, c->postflight
    };
    const MOJOSHADER_parseData *result = assemble_result(c, parts, STATICARRAYLEN(parts));
    for (unsigned i = 0; i < STATICARRAYLEN(parts); ++i) buffer_destroy(parts[i]);
    buffer_destroy(c->ignore);
    errorlist_destroy(c->errors);
    RegisterList *heads[] = {
        &c->defined_registers, &c->used_registers, &c->uniforms, &c->attributes, &c->samplers
    };
#define DRAIN(type,head) while (head) { type *node = head; head = node->next; Free(c, node); }
    for (unsigned i = 0; i < STATICARRAYLEN(heads); ++i) {
        DRAIN(RegisterList, heads[i]->next)
    }
    DRAIN(VariableList, c->variables)
    DRAIN(ConstantsList, c->constants)
#undef DRAIN
    MOJOSHADER_freePreshader(c->preshader);
    free_symbols(c->free, c->malloc_data, c->ctab.symbols, c->ctab.symbol_count);
    Free(c, (void *)c->mainfn);
    return result;
}

const MOJOSHADER_parseData *MOJOSHADER_parse(const char *profile, const char *mainfn,
    const unsigned char *tokenbuf, const unsigned int bufsize,
    const MOJOSHADER_swizzle *swiz, const unsigned int swizcount,
    const MOJOSHADER_samplerMap *smap, const unsigned int smapcount,
    MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    if (!m && !f) {
        m = MOJOSHADER_internal_malloc;
        f = MOJOSHADER_internal_free;
    }
    if (!m || !f) return &MOJOSHADER_out_of_mem_data;
    Context c = {0};
    c.malloc = m;
    c.free = f;
    c.malloc_data = d;
    c.errors = errorlist_create(MallocBridge, FreeBridge, &c);
    if (!c.errors) return &MOJOSHADER_out_of_mem_data;
    c.current_position = MOJOSHADER_POSITION_BEFORE;
    c.endline = ENDLINE_STR;
    c.endline_len = sizeof(ENDLINE_STR) - 1;
    c.last_address_reg_component = -1;
    reset_pads(&c);
    set_output(&c, &c.mainline);
    if (mainfn && strlen(mainfn) > 55) failf(&c, "Main function name '%s' is too big", mainfn);
    choose_profile(&c, profile);
    if (!c.isfail) {
        c.mainfn = StrDup(&c, mainfn ? mainfn : "main");
        c.orig_tokens = c.tokens = (const uint32 *)tokenbuf;
        // A zero size requests an END-terminated stream.
        c.know_shader_size = bufsize != 0;
        c.tokencount = bufsize ? bufsize / 4 : UINT32_MAX;
        c.samplermap = smap;
        c.samplermap_count = smapcount;
        c.swizzles = swiz;
        c.swizzles_count = swiz ? swizcount : 0;
        if (swizcount && !swiz) fail(&c, "invalid swizzle");
        if (swizcount > INT_MAX / sizeof *swiz) out_of_memory(&c);
        if (!c.out_of_memory) translate(&c, profile);
    }
    return finish(&c);
}
