#define __MOJOSHADER_INTERNAL__ 1
#include "mojoshader_profile.h"

#if SUPPORT_PROFILE_ARB1
#ifdef __GNUC__
#pragma GCC visibility push(hidden)
#endif

typedef char Text[64];
#define EMIT(name) void emit_ARB1_##name(Context *c)
#define line(...) output_line(c, __VA_ARGS__)

static const char *temp_decl(const Context *c)
{
    (void)c;
    return support_nv4(c) ? "FLOAT TEMP" : "TEMP";
}

static void unsupported(Context *c, const char *what)
{
    failf(c, "%s unsupported in %s profile", what, c->profile->name);
}

static int structured(Context *c)
{
    return support_nv4(c) || (shader_is_pixel(c) && support_nv2(c));
}

void emit_ARB1_start(Context *c, const char *name)
{
    int vertex = shader_is_vertex(c);
    int version = 0;
    if (!vertex && !shader_is_pixel(c)) {
        failf(c, "Shader type %u unsupported in this profile.", (unsigned)c->shader_type);
        return;
    }
    set_output(c, &c->preflight);
#if SUPPORT_PROFILE_ARB1_NV
    if (!strcmp(name, MOJOSHADER_PROFILE_NV4)) version = 4;
    if (!strcmp(name, MOJOSHADER_PROFILE_NV3)) version = 3;
    if (!strcmp(name, MOJOSHADER_PROFILE_NV2)) version = 2;
    c->profile_supports_nv2 = version >= 2;
    c->profile_supports_nv3 = version >= 3;
    c->profile_supports_nv4 = version >= 4;
#endif
    if (!version && strcmp(name, MOJOSHADER_PROFILE_ARB1))
        failf(c, "Profile '%s' unsupported or unknown.", name);
    else {
        line("!!%s%cp%d.0", version == 4 ? "NV" : "ARB", vertex ? 'v' : 'f', version == 4 ? 4 : 1);
        if (version == 2 || version == 3)
            line("OPTION NV_%s_program%d;", vertex ? "vertex" : "fragment", vertex ? version : 2);
    }
    set_output(c, &c->mainline);
}

EMIT(end)
{
    if (!shader_version_atleast(c, 2, 0) && shader_is_pixel(c)) {
        set_used_register(c, REG_TYPE_COLOROUT, 0, 1);
        line("MOV oC0, r0;");
    }
    line("END");
}

EMIT(finalize)
{
    push_output(c, &c->preflight);
    if (shader_is_vertex(c) && !c->arb1_wrote_position) line("OPTION ARB_position_invariant;");
    if (shader_is_pixel(c) && c->have_multi_color_outputs) line("OPTION ARB_draw_buffers;");
    pop_output(c);
    push_output(c, &c->globals);
    for (int i = 0; i < c->max_scratch_registers; ++i) line("%s scratch%d;", temp_decl(c), i);
    c->scratch_registers = c->max_scratch_registers;
    if (support_nv2(c) && !structured(c))
        for (int i = 0; i < c->max_reps; ++i) line("TEMP rep%d;", i);
    pop_output(c);
}

const char *get_ARB1_varname(Context *c, const RegisterType bank, const int index)
{
    return get_D3D_varname(c, bank, index);
}

static void array_id(Text out, int index, int length)
{
    snprintf(out, sizeof(Text), "c_array_%d_%d", index, length);
}

const char *get_ARB1_const_array_varname(Context *c, int base, int size)
{
    Text name;
    array_id(name, base, size);
    return StrDup(c, name);
}

static void raw_dest(Context *c, Text out)
{
    get_D3D_varname_in_buf(c, c->dest_arg.regtype, c->dest_arg.regnum, out, sizeof(Text));
}

static void raw_src(Context *c, size_t n, Text out)
{
    if (n >= STATICARRAYLEN(c->source_args)) {
        *out = 0;
        fail(c, "Too many source args");
        return;
    }
    const SourceArgInfo *arg = c->source_args + n;
    get_D3D_varname_in_buf(c, arg->regtype, arg->regnum, out, sizeof(Text));
}

void emit_ARB1_global(Context *c, RegisterType type, int n)
{
    Text name;
    get_D3D_varname_in_buf(c, type, n, name, sizeof name);
    push_output(c, &c->globals);
    if (type == REG_TYPE_TEMP)
        line("%s %s;", temp_decl(c), name);
    else if (type != REG_TYPE_ADDRESS)
        fail(c, "BUG: we used a register we don't know how to define.");
    else if (shader_is_vertex(c)) {
        line("%s %s;", support_nv4(c) ? "INT TEMP" : "ADDRESS", name);
        if (!support_nv2(c)) line("TEMP addr%d;", n);
    } else if (!shader_version_atleast(c, 1, 4)) {
        line("%s %s;", temp_decl(c), name);
        push_output(c, &c->mainline_top);
        line("MOV %s, fragment.texcoord[%d];", name, n);
        pop_output(c);
    }
    pop_output(c);
}

static int next_local(Context *c)
{
    return c->uniform_int4_count + c->uniform_float4_count + c->uniform_bool_count;
}

void emit_ARB1_array(Context *c, VariableList *v)
{
    Text id;
    array_id(id, v->index, v->count);
    int start = v->emit_position = next_local(c);
    push_output(c, &c->globals);
    line("PARAM %s[%d] = { program.local[%d..%d] };", id, v->count, start, start + v->count - 1);
    pop_output(c);
}

static void vec4(Context *c, const float *values, const char *name, int comma)
{
    char digits[4][32];
    for (int i = 0; i < 4; ++i)
        floatstr(c, digits[i], sizeof digits[i], values[i], 1);
    line("%s%s%s{ %s, %s, %s, %s }%s", name ? "PARAM " : "", name ? name : "",
         name ? " = " : "", digits[0], digits[1], digits[2], digits[3], name ? ";" : comma ? "," : "");
}

void emit_ARB1_const_array(Context *c, const ConstantsList *p, int base, int count)
{
    Text name;
    array_id(name, base, count);
    push_output(c, &c->globals);
    line("PARAM %s[%d] = {", name, count);
    ++c->indent;
    while (count > 0 && p) {
        if (p->constant.type == MOJOSHADER_UNIFORM_FLOAT)
            vec4(c, p->constant.value.f, NULL, --count);
        p = p->next;
    }
    --c->indent;
    line("};");
    pop_output(c);
}

void emit_ARB1_uniform(Context *c, RegisterType bank, int reg, const VariableList *v)
{
    Text name, storage = "program.local";
    get_D3D_varname_in_buf(c, bank, reg, name, sizeof name);
    int slot = next_local(c);
    if (v) {
        slot = reg - v->index;
        if (v->constant) array_id(storage, v->index, v->count);
        else slot += v->emit_position;
    }
    push_output(c, &c->globals);
    line("PARAM %s = %s[%d];", name, storage, slot);
    pop_output(c);
}

void emit_ARB1_sampler(Context *c, int unit, TextureType type, int bem)
{
    (void)type;
    if (!bem) return;
    push_output(c, &c->globals);
    for (int i = 0; i < 2; ++i) {
        line("PARAM s%d_texbem%s = program.local[%d];", unit, i ? "l" : "", next_local(c));
        c->uniform_float4_count++;
    }
    pop_output(c);
}

EMIT(DEF)
{
    Text name;
    float values[4];
    memcpy(values, c->dwords, sizeof values);
    raw_dest(c, name);
    push_output(c, &c->globals);
    vec4(c, values, name, 0);
    pop_output(c);
}

EMIT(DEFI)
{
    Text name;
    raw_dest(c, name);
    const uint32 *v = c->dwords;
    push_output(c, &c->globals);
    line("PARAM %s = { %d, %d, %d, %d };", name, (int)v[0], (int)v[1], (int)v[2], (int)v[3]);
    pop_output(c);
}

EMIT(DEFB)
{
    Text name;
    raw_dest(c, name);
    push_output(c, &c->globals);
    line("PARAM %s = %d;", name, !!c->dwords[0]);
    pop_output(c);
}

static void vertex_binding(Context *c, const char *id, RegisterType type, int reg,
                           MOJOSHADER_usage usage, int index)
{
    if (type == REG_TYPE_INPUT) {
        line("ATTRIB %s = vertex.attrib[%d];", id, c->assigned_vertex_attributes++);
        return;
    }
    char suffix[16] = "";
    if (index) snprintf(suffix, sizeof suffix, "%u", (unsigned)index);
    if (!shader_version_atleast(c, 3, 0)) {
        if (type == REG_TYPE_RASTOUT) {
            type = REG_TYPE_OUTPUT;
            if (reg == RASTOUT_TYPE_POSITION) usage = MOJOSHADER_USAGE_POSITION;
            if (reg == RASTOUT_TYPE_POINT_SIZE) usage = MOJOSHADER_USAGE_POINTSIZE;
            if (reg == RASTOUT_TYPE_FOG) usage = MOJOSHADER_USAGE_FOG;
        } else if (type == REG_TYPE_ATTROUT || type == REG_TYPE_TEXCRDOUT) {
            usage = type == REG_TYPE_ATTROUT ? MOJOSHADER_USAGE_COLOR : MOJOSHADER_USAGE_TEXCOORD;
            type = REG_TYPE_OUTPUT;
            index = reg;
        }
    }
    if (type != REG_TYPE_OUTPUT) {
        fail(c, "unknown vertex shader attribute register");
        return;
    }
    const char *semantic = NULL;
    switch (usage) {
        case MOJOSHADER_USAGE_POSITION:
            c->arb1_wrote_position = 1;
            semantic = "position";
            break;
        case MOJOSHADER_USAGE_POINTSIZE: semantic = "pointsize"; break;
        case MOJOSHADER_USAGE_FOG: semantic = "fogcoord"; break;
        case MOJOSHADER_USAGE_TEXCOORD:
            line("OUTPUT %s = result.texcoord[%u];", id, (unsigned)index);
            return;
        case MOJOSHADER_USAGE_COLOR:
            if (index == 0) semantic = "color.primary";
            if (index == 1) semantic = "color.secondary";
            *suffix = 0;
            break;
        default: break;
    }
    if (semantic) line("OUTPUT %s = result.%s%s;", id, semantic, suffix);
    else line("%s %s;", temp_decl(c), id);
}

static void pixel_binding(Context *c, const char *id, RegisterType type, int reg,
                          MOJOSHADER_usage usage, int index, int centroid)
{
    if (centroid && !support_nv4(c)) {
        unsupported(c, "centroid");
        return;
    }
    const char *attrib = centroid ? "CENTROID ATTRIB" : "ATTRIB";
    switch (type) {
        case REG_TYPE_COLOROUT:
        case REG_TYPE_DEPTHOUT:
            if (type == REG_TYPE_COLOROUT && c->have_multi_color_outputs)
                line("OUTPUT %s = result.color[%u];", id, (unsigned)reg);
            else {
                char suffix[16] = "";
                if (index) snprintf(suffix, sizeof suffix, "%u", (unsigned)index);
                line("OUTPUT %s = result.%s%s;", id, type == REG_TYPE_COLOROUT ? "color" : "depth", suffix);
            }
            break;
        case REG_TYPE_TEXTURE:
        case REG_TYPE_INPUT:
            if (usage == MOJOSHADER_USAGE_TEXCOORD && shader_version_atleast(c, 1, 4))
                line("%s %s = fragment.texcoord[%u];", attrib, id, (unsigned)index);
            if (usage == MOJOSHADER_USAGE_COLOR) {
                if ((unsigned)index > 1) fail(c, "unsupported color index");
                else line("%s %s = fragment.color.%s;", attrib, id, index ? "secondary" : "primary");
            }
            break;
        case REG_TYPE_MISCTYPE:
            if (reg == MISCTYPE_TYPE_POSITION) line("%s %s = fragment.position;", attrib, id);
            else if (reg != MISCTYPE_TYPE_FACE) fail(c, "BUG: unhandled misc register");
            else if (support_nv4(c)) line("%s %s = fragment.facing;", attrib, id);
            else unsupported(c, "vFace");
            break;
        default: fail(c, "unknown pixel shader attribute register");
    }
}

void emit_ARB1_attribute(Context *c, RegisterType type, int reg, MOJOSHADER_usage usage,
                         int index, int mask, int flags)
{
    (void)mask;
    Text name;
    get_D3D_varname_in_buf(c, type, reg, name, sizeof name);
    push_output(c, &c->globals);
    if (shader_is_vertex(c)) vertex_binding(c, name, type, reg, usage, index);
    else if (shader_is_pixel(c)) pixel_binding(c, name, type, reg, usage, index, flags & MOD_CENTROID);
    else fail(c, "Unknown shader type");
    pop_output(c);
}

static void scratch(Context *c, Text out)
{
    snprintf(out, sizeof(Text), "scratch%d", c->scratch_registers++);
    if (c->max_scratch_registers < c->scratch_registers)
        c->max_scratch_registers = c->scratch_registers;
}

static void address(Context *c, const SourceArgInfo *a, Text out)
{
    Text table = "vertex.attrib", base;
    char offset[20] = "";
    int lane = a->relative_component;
    get_D3D_varname_in_buf(c, a->relative_regtype, a->relative_regnum, base, sizeof base);
    if (!support_nv2(c)) {
        if (lane != c->last_address_reg_component) {
            line("ARL %s.x, addr%d.%c;", base, a->relative_regnum, swizzle_channels[lane]);
            c->last_address_reg_component = lane;
        }
        lane = 0;
    }
    if (a->regtype != REG_TYPE_INPUT) {
        const VariableList *v = a->relative_array;
        if (!v) {
            *out = 0;
            fail(c, "relative addressing of indeterminate array");
            return;
        }
        array_id(table, v->index, v->count);
        if (a->regnum != v->index)
            snprintf(offset, sizeof offset, " + %d", a->regnum - v->index);
    }
    snprintf(out, sizeof(Text), "%s[%s.%c%s]", table, base, swizzle_channels[lane], offset);
}

#define HALF4 "{ 0.5, 0.5, 0.5, 0.5 }"
#define UNIT4 "{ 1.0, 1.0, 1.0, 1.0 }"
#define TWO4 "{ 2.0, 2.0, 2.0, 2.0 }"

static void source(Context *c, size_t i, Text out)
{
    if (i >= STATICARRAYLEN(c->source_args)) {
        fail(c, "Too many source args");
        *out = 0;
        return;
    }
    const SourceArgInfo *a = c->source_args + i;
    Text reg, tmp;
    if (a->relative) address(c, a, reg);
    else raw_src(c, i, reg);

    SourceMod mod = a->src_mod;
    int negative = mod == SRCMOD_NEGATE || mod == SRCMOD_BIASNEGATE ||
        mod == SRCMOD_SIGNNEGATE || mod == SRCMOD_X2NEGATE || mod == SRCMOD_ABSNEGATE;
    const char *bars = support_nv2(c) && (mod == SRCMOD_ABS || mod == SRCMOD_ABSNEGATE) ? "|" : "";
    const char *expr = reg;
    if (mod > SRCMOD_NEGATE && !*bars) {
        scratch(c, tmp);
        expr = tmp;
        switch (mod) {
            case SRCMOD_BIAS: case SRCMOD_BIASNEGATE: line("SUB %s, %s, " HALF4 ";", tmp, reg); break;
            case SRCMOD_X2: case SRCMOD_X2NEGATE: line("MUL %s, %s, " TWO4 ";", tmp, reg); break;
            case SRCMOD_SIGN: case SRCMOD_SIGNNEGATE:
                line("MAD %s, %s, " TWO4 ", { -1.0, -1.0, -1.0, -1.0 };", tmp, reg);
                break;
            case SRCMOD_COMPLEMENT: line("SUB %s, " UNIT4 ", %s;", tmp, reg); break;
            case SRCMOD_ABS: case SRCMOD_ABSNEGATE: line("ABS %s, %s;", tmp, reg); break;
            case SRCMOD_DZ: case SRCMOD_DW: case SRCMOD_NOT:
                failf(c, "SRCMOD_%s currently unsupported in arb1",
                      mod == SRCMOD_DZ ? "DZ" : mod == SRCMOD_DW ? "DW" : "NOT");
                break;
            default: break;
        }
    }
    char swiz[6] = "";
    if (support_nv4(c) && a->regtype == REG_TYPE_MISCTYPE && a->regnum == MISCTYPE_TYPE_FACE)
        memcpy(swiz, ".x", 3);
    else if (!no_swizzle(a->swizzle) && !isscalar(c, c->shader_type, a->regtype, a->regnum)) {
        int lanes = replicate_swizzle(a->swizzle) ? 1 : 4;
        swiz[0] = '.';
        for (int j = 0; j < lanes; ++j)
            swiz[j+1] = swizzle_channels[(a->swizzle >> (j*2)) & 3];
    }
    snprintf(out, sizeof(Text), "%s%s%s%s%s", negative ? "-" : "", bars, expr, swiz, bars);
}

static void destination(Context *c, Text out, int mask)
{
    const DestArgInfo *d = &c->dest_arg;
    char number[16], suffix[6] = "";
    const char *bank = get_D3D_register_string(c, d->regtype, d->regnum, number, sizeof number);
    if (!bank || c->predicated) {
        fail(c, bank ? "dest register predication currently unsupported in arb1" :
                       "Unknown destination register type.");
        *out = 0;
        return;
    }
    if (mask != 15 && !isscalar(c, c->shader_type, d->regtype, d->regnum)) {
        int len = 1;
        suffix[0] = '.';
        for (int i = 0; i < 4; ++i)
            if (mask & (1 << i)) suffix[len++] = swizzle_channels[i];
    }
    const char *pp = (d->result_mod & MOD_PP) && support_nv4(c) ? "H" : "";
    const char *sat = "";
    if (d->result_mod & MOD_SATURATE)
        sat = support_nv4(c) ? ".SAT" : shader_is_pixel(c) ? "_SAT" : "";
    snprintf(out, sizeof(Text), "%s%s %s%s%s", pp, sat, bank, number, suffix);
}

static void finish(Context *c)
{
    const DestArgInfo *d = &c->dest_arg;
    Text dst, id;
    if (d->result_shift) {
        static const char *const factors[] = {"2.0", "4.0", "8.0", "0.125", "0.25", "0.5"};
        int shift = d->result_shift;
        destination(c, dst, d->writemask);
        if ((shift >= 1 && shift <= 3) || (shift >= 13 && shift <= 15)) {
            raw_dest(c, id);
            line("MUL%s, %s, %s;", dst, id, factors[shift < 4 ? shift - 1 : shift - 10]);
        }
    }
    if ((d->result_mod & MOD_SATURATE) && !support_nv4(c) && shader_is_vertex(c)) {
        raw_dest(c, id);
        destination(c, dst, d->writemask);
        line("MIN%s, %s, 1.0;", dst, id);
        line("MAX%s, %s, 0.0;", dst, id);
    }
}

typedef struct { Text dst, src[3]; } Args;

static void operands(Context *c, Args *args, int n)
{
    destination(c, args->dst, c->dest_arg.writemask);
    for (int i = 0; i < n; ++i) source(c, i, args->src[i]);
}

static void arithmetic(Context *c, const char *op, int n)
{
    Args a;
    operands(c, &a, n);
    if (n == 1) line("%s%s, %s;", op, a.dst, a.src[0]);
    if (n == 2) line("%s%s, %s, %s;", op, a.dst, a.src[0], a.src[1]);
    if (n == 3) line("%s%s, %s, %s, %s;", op, a.dst, a.src[0], a.src[1], a.src[2]);
    finish(c);
}

#define EMPTY(op) EMIT(op) { (void)c; }
EMPTY(phase) EMPTY(NOP) EMPTY(RESERVED) EMPTY(DCL)
EMPTY(TEXM3X2PAD) EMPTY(TEXM3X3PAD)

#define REJECT(op) EMIT(op) { failf(c, "%s unimplemented in %s profile", #op, c->profile->name); }
REJECT(LOOP) REJECT(ENDLOOP) REJECT(BREAKC) REJECT(BREAKP) REJECT(SETP)
REJECT(TEXCRD) REJECT(TEXREG2AR) REJECT(TEXREG2GB) REJECT(TEXREG2RGB)
REJECT(TEXDP3TEX) REJECT(TEXM3X2DEPTH) REJECT(TEXDP3) REJECT(TEXDEPTH) REJECT(BEM)

#define SIMPLE(op,n) EMIT(op) { arithmetic(c, #op, n); }
SIMPLE(MOV,1) SIMPLE(RCP,1) SIMPLE(LIT,1) SIMPLE(ABS,1) SIMPLE(FRC,1)
SIMPLE(ADD,2) SIMPLE(SUB,2) SIMPLE(MUL,2) SIMPLE(DP3,2) SIMPLE(DP4,2)
SIMPLE(MIN,2) SIMPLE(MAX,2) SIMPLE(SLT,2) SIMPLE(SGE,2) SIMPLE(DST,2)
SIMPLE(MAD,3)
EMIT(EXP) { arithmetic(c, "EX2", 1); }
EMIT(EXPP) { emit_ARB1_EXP(c); }
EMIT(CRS) { arithmetic(c, "XPD", 2); }
EMIT(DSX) { if (support_nv2(c)) arithmetic(c, "DDX", 1); else unsupported(c, "DSX"); }
EMIT(DSY) { if (support_nv2(c)) arithmetic(c, "DDY", 1); else unsupported(c, "DSY"); }

static void magnitude(Context *c, const char *op, int power, int rsq)
{
    SourceMod *m = &c->source_args->src_mod;
    if (*m == SRCMOD_NONE || *m == SRCMOD_ABSNEGATE || (rsq && *m == SRCMOD_NEGATE))
        *m = SRCMOD_ABS;
    if (*m == SRCMOD_ABS) {
        arithmetic(c, op, 1 + power);
        return;
    }
    Args a;
    Text temp;
    operands(c, &a, 1 + power);
    scratch(c, temp);
    line("ABS %s, %s;", temp, a.src[0]);
    line("%s%s, %s.x%s%s;", op, a.dst, temp, power ? ", " : "", power ? a.src[1] : "");
    finish(c);
}

EMIT(POW) { magnitude(c, "POW", 1, 0); }
EMIT(LOG) { magnitude(c, "LG2", 0, 0); }
EMIT(LOGP) { emit_ARB1_LOG(c); }
EMIT(RSQ)
{
    if (support_nv4(c)) magnitude(c, "RSQ", 0, 1);
    else arithmetic(c, "RSQ", 1);
}

EMIT(LRP)
{
    if (shader_is_pixel(c)) {
        arithmetic(c, "LRP", 3);
        return;
    }
    Args a;
    Text delta;
    operands(c, &a, 3);
    scratch(c, delta);
    line("SUB %s, %s, %s;", delta, a.src[1], a.src[2]);
    line("MAD%s, %s, %s, %s;", a.dst, delta, a.src[0], a.src[2]);
    finish(c);
}

EMIT(DP2ADD)
{
    if (support_nv4(c)) {
        arithmetic(c, "DP2A", 3);
        return;
    }
    Args a;
    Text t;
    operands(c, &a, 3);
    scratch(c, t);
    line("MUL %s, %s, %s;", t, a.src[0], a.src[1]);
    line("ADD %s, %s.x, %s.y;", t, t, t);
    line("ADD%s, %s.x, %s;", a.dst, t, a.src[2]);
    finish(c);
}

static void compare(Context *c, int bias)
{
    Args a;
    Text tmp;
    operands(c, &a, 3);
    if (bias) {
        scratch(c, tmp);
        line("SUB %s, %s, " HALF4 ";", tmp, a.src[0]);
    }
    line("CMP%s, %s, %s, %s;", a.dst, bias ? tmp : a.src[0], a.src[2], a.src[1]);
    finish(c);
}

EMIT(CND) { compare(c, 1); }
EMIT(CMP) { compare(c, 0); }

static void matrix(Context *c, int width, int height)
{
    Text vec, row, out;
    source(c, 0, vec);
    for (int i = 0; i < height; ++i) {
        source(c, i + 1, row);
        destination(c, out, 1 << i);
        line("DP%d%s, %s, %s;", width, out, vec, row);
    }
    finish(c);
}

#define MATRIX(w,h) EMIT(M##w##X##h) { matrix(c, w, h); }
MATRIX(4,4) MATRIX(4,3) MATRIX(3,4) MATRIX(3,3) MATRIX(3,2)

EMIT(SGN)
{
    if (support_nv2(c)) {
        arithmetic(c, "SSG", 1);
        return;
    }
    Args a;
    Text neg, pos;
    operands(c, &a, 1);
    scratch(c, neg);
    scratch(c, pos);
    line("SLT %s, %s, 0.0;", neg, a.src[0]);
    line("SLT %s, -%s, 0.0;", pos, a.src[0]);
    line("ADD%s -%s, %s;", a.dst, neg, pos);
    finish(c);
}

EMIT(NRM)
{
    if (structured(c)) {
        arithmetic(c, "NRM", 1);
        return;
    }
    Args a;
    Text t;
    operands(c, &a, 1);
    scratch(c, t);
    line("DP3 %s.w, %s, %s;", t, a.src[0], a.src[0]);
    line("RSQ %s.w, %s.w;", t, t);
    line("MUL%s, %s.w, %s;", a.dst, t, a.src[0]);
    finish(c);
}

EMIT(MOVA)
{
    if (support_nv2(c) || support_nv3(c)) {
        arithmetic(c, support_nv4(c) ? "ROUND.S" : "ARR", 1);
        return;
    }
    Text value, sign, target;
    source(c, 0, value);
    scratch(c, sign);
    snprintf(target, sizeof target, "addr%d", c->dest_arg.regnum);
    if (shader_is_vertex(c)) {
        line("SLT %s, %s, 0.0;", sign, value);
        line("MAD %s, %s, -2.0, 1.0;", sign, sign);
    } else line("CMP %s, %s, -1.0, 1.0;", sign, value);
    line("ABS %s, %s;", target, value);
    line("ADD %s, %s, 0.5;", target, target);
    line("FLR %s, %s;", target, target);
    line("MUL %s, %s, %s;", target, target, sign);
    c->last_address_reg_component = -1;
}

EMIT(SINCOS)
{
    int mask = c->dest_arg.writemask;
    Text result, angle;
    if (shader_is_pixel(c) || support_nv4(c)) {
        destination(c, result, mask);
        source(c, 0, angle);
        if (mask >= 1 && mask <= 3)
            line("%s%s, %s;", mask == 1 ? "COS" : mask == 2 ? "SIN" : "SCS", result, angle);
    } else if (support_nv2(c)) {
        raw_dest(c, result);
        source(c, 0, angle);
        if (mask == 1 || mask == 3) line("COS %s.x, %s;", result, angle);
        if (mask == 2 || mask == 3) line("SIN %s.y, %s;", result, angle);
    } else {
        Text t;
        raw_dest(c, result);
        raw_src(c, 0, angle);
        if (mask >= 1 && mask <= 3) scratch(c, t);
        for (int i = 0; i < 2 && mask <= 3; ++i) {
            if (!(mask & (1 << i))) continue;
            if (i) {
                line("ADD %s.x, %s.x, 1.57079637050628662109375;", t, angle);
                line("SGE %s.y, %s.x, 3.1415927410125732421875;", t, t);
                line("MAD %s.x, %s.y, -6.283185482025146484375, %s.x;", t, t, t);
            }
            line("ABS %s.x, %s.x;", result, angle);
            line("MUL %s.x, %s.x, -0.40528473456935108577551785283891;", result, result);
            line("MUL %s.x, %s.x, 1.2732395447351626861510701069801;", t, angle);
            line("MAD %s.%c, %s.x, %s.x, %s.x;", result, swizzle_channels[i], result, angle, t);
        }
    }
    if (!isfail(c)) finish(c);
}

static int can_branch(Context *c)
{
    if (support_nv2(c)) return 1;
    unsupported(c, "branching");
    return 0;
}

EMIT(CALL)
{
    Text label;
    if (!can_branch(c)) return;
    raw_src(c, 0, label);
    line("CAL %s;", label);
}

EMIT(CALLNZ)
{
    Text label, test, t;
    if (!can_branch(c)) return;
    raw_src(c, 0, label);
    raw_src(c, 1, test);
    scratch(c, t);
    line("MOVC %s, %s;", t, test);
    line("CAL %s (NE.x);", label);
}

EMIT(LABEL)
{
    if (!support_nv2(c)) return;
    Text label;
    if (!reglist_find(&c->used_registers, REG_TYPE_LABEL, c->source_args->regnum))
        set_output(c, &c->ignore);
    raw_src(c, 0, label);
    line("%s:", label);
}

EMIT(RET)
{
    if (support_nv2(c)) line("RET;");
    set_output(c, &c->mainline);
}

static int push_labels(Context *c, int count)
{
    int id = c->assigned_branch_labels;
    c->assigned_branch_labels += count;
    int pos = c->branch_labels_stack_index;
    if ((size_t)pos > STATICARRAYLEN(c->branch_labels_stack) - count) {
        failf(c, "%s nesting exceeds the supported branch depth", count == 1 ? "IF" : "REP");
        return -1;
    }
    for (int i = 0; i < count; ++i) c->branch_labels_stack[pos + i] = id + i;
    c->branch_labels_stack_index += count;
    return id;
}

EMIT(REP)
{
    Text n;
    source(c, 0, n);
    if (structured(c)) line("REP %s;", n);
    else if (!support_nv2(c)) fail(c, "branching unsupported in this profile");
    else {
        int id = push_labels(c, 2);
        if (id < 0) return;
        line("MOVC rep%d.x, %s;", c->reps, n);
        line("BRA branch_label%d (LE.x);", id + 1);
        line("branch_label%d:", id);
    }
}

EMIT(ENDREP)
{
    if (structured(c)) line("ENDREP;");
    else if (!support_nv2(c)) fail(c, "branching unsupported in this profile");
    else if (c->branch_labels_stack_index < 2) fail(c, "missing REP labels");
    else {
        c->branch_labels_stack_index -= 2;
        const int *ids = c->branch_labels_stack + c->branch_labels_stack_index;
        line("SUBC rep%d.x, rep%d.x, 1.0;", c->reps, c->reps);
        line("BRA branch_label%d (GT.x);", ids[0]);
        line("branch_label%d:", ids[1]);
    }
}

EMIT(BREAK)
{
    int pos = c->branch_labels_stack_index;
    if (!can_branch(c)) return;
    if (structured(c)) line("BRK;");
    else if (pos < 2 || (size_t)pos >= STATICARRAYLEN(c->branch_labels_stack))
        fail(c, "invalid BREAK label index");
    else line("BRA branch_label%d;", c->branch_labels_stack[pos]);
}

static void conditional(Context *c)
{
    if (structured(c)) line("IF NE.x;");
    else {
        int id = push_labels(c, 1);
        if (id >= 0) line("BRA branch_label%d (EQ.x);", id);
    }
}

EMIT(IF)
{
    if (!can_branch(c)) return;
    Text t, condition;
    scratch(c, t);
    source(c, 0, condition);
    line("MOVC %s.x, %s;", t, condition);
    conditional(c);
}

EMIT(IFC)
{
    static const char *const tests[] = { "SGTC", "SEQC", "SGEC", "SLTC", "SNEC", "SLEC" };
    if (!can_branch(c)) return;
    unsigned code = c->instruction_controls - 1;
    if (code >= STATICARRAYLEN(tests)) {
        fail(c, "unknown comparison control");
        return;
    }
    Text a, b, t;
    source(c, 0, a);
    source(c, 1, b);
    scratch(c, t);
    line("%s %s.x, %s, %s;", tests[code], t, a, b);
    conditional(c);
}

static void end_block(Context *c, int has_else)
{
    if (!can_branch(c)) return;
    if (structured(c)) line("%s;", has_else ? "ELSE" : "ENDIF");
    else if (c->branch_labels_stack_index <= 0) fail(c, "missing IF label");
    else {
        int pos = c->branch_labels_stack_index - 1;
        int id = c->branch_labels_stack[pos];
        if (has_else) {
            c->branch_labels_stack[pos] = c->assigned_branch_labels++;
            line("BRA branch_label%d;", c->branch_labels_stack[pos]);
        } else --c->branch_labels_stack_index;
        line("branch_label%d:", id);
    }
}

EMIT(ELSE) { end_block(c, 1); }
EMIT(ENDIF) { end_block(c, 0); }

static const RegisterList *lookup_sampler(Context *c, int unit)
{
    return reglist_find(&c->samplers, REG_TYPE_SAMPLER, unit);
}

static void sample_texture(Context *c, const char *mnemonic, int gradients)
{
    Text dst, coord, dx, dy;
    if (support_nv4(c)) c->dest_arg.result_mod &= ~MOD_PP;
    destination(c, dst, c->dest_arg.writemask);
    int implicit = !shader_version_atleast(c, 1, 4);
    int unit = implicit ? c->dest_arg.regnum : c->source_args[1].regnum;
    if (implicit) raw_dest(c, coord);
    else source(c, 0, coord);
    if (gradients) {
        source(c, 2, dx);
        source(c, 3, dy);
    }
    const RegisterList *sampler = lookup_sampler(c, unit);
    if (!sampler) {
        fail(c, "TEXLD using undeclared sampler");
        return;
    }
    if (!implicit && !no_swizzle(c->source_args[1].swizzle))
        fail(c, "BUG: can't handle TEXLD with sampler swizzle at the moment");
    const char *target;
    switch (sampler->index) {
        case TEXTURE_TYPE_CUBE: target = "CUBE"; break;
        case TEXTURE_TYPE_VOLUME: target = "3D"; break;
        case TEXTURE_TYPE_2D: target = "2D"; break;
        default:
            fail(c, "unknown texture type");
            return;
    }
    if (gradients)
        line("%s%s, %s, %s, %s, texture[%d], %s;", mnemonic, dst, coord, dx, dy, unit, target);
    else line("%s%s, %s, texture[%d], %s;", mnemonic, dst, coord, unit, target);
}

EMIT(TEXLD)
{
    if (!shader_version_atleast(c, 1, 4)) sample_texture(c, "TEX", 0);
    else if (!shader_version_atleast(c, 2, 0)) fail(c, "TEXLD == Shader Model 1.4 unimplemented.");
    else switch (c->instruction_controls) {
        case CONTROL_TEXLD: sample_texture(c, "TEX", 0); break;
        case CONTROL_TEXLDP: sample_texture(c, "TXP", 0); break;
        case CONTROL_TEXLDB: sample_texture(c, "TXB", 0); break;
    }
}

EMIT(TEXLDD)
{
    sample_texture(c, support_nv2(c) ? "TXD" : "TEX", support_nv2(c));
}

EMIT(TEXLDL)
{
    if (shader_is_vertex(c) && !support_nv3(c)) unsupported(c, "Vertex shader TEXLDL");
    else if (shader_is_pixel(c) && !support_nv2(c)) unsupported(c, "Pixel shader TEXLDL");
    else sample_texture(c, "TXL", 0);
}

EMIT(TEXKILL)
{
    Text id;
    raw_dest(c, id);
    line("KIL %s.xyzx;", id);
}

static void bump_map(Context *c, int luminance)
{
    Text t, dst, src;
    int unit = c->dest_arg.regnum;
    raw_dest(c, dst);
    raw_src(c, 0, src);
    scratch(c, t);
    line("MUL %s, s%d_texbem.xzyw, %s.xyxy;", t, unit, src);
    line("ADD %s.xy, %s.xzxx, %s.ywxx;", t, t, t);
    line("ADD %s.xy, %s, %s;", t, t, dst);
    line("TEX %s, %s, texture[%d], 2D;", dst, t, unit);
    if (luminance) {
        line("MAD %s, %s.zzzz, s%d_texbeml.xxxx, s%d_texbeml.yyyy;", t, src, unit, unit);
        line("MUL %s, %s, %s;", dst, dst, t);
    }
    finish(c);
}

EMIT(TEXBEM) { bump_map(c, 0); }
EMIT(TEXBEML) { bump_map(c, 1); }

EMIT(TEXM3X2TEX)
{
    if (c->texm3x2pad_src0 == -1) return;
    Text dst;
    raw_dest(c, dst);
    line("DP3 %s.y, t%d, %s;", dst, c->source_args->regnum, dst);
    line("DP3 %s.x, t%d, t%d;", dst, c->texm3x2pad_src0, c->texm3x2pad_dst0);
    line("TEX %s, %s, texture[%d], 2D;", dst, dst, c->dest_arg.regnum);
    finish(c);
}

static void texture_matrix(Context *c, int sample, int reflect, int from_w)
{
    if (c->texm3x3pad_src1 == -1) return;
    Text dst, factor, inv, eye;
    raw_dest(c, dst);
    if (reflect) {
        scratch(c, factor);
        scratch(c, inv);
        if (from_w) {
            scratch(c, eye);
            line("MOV %s.x, t%d.w;", eye, c->texm3x3pad_dst0);
            line("MOV %s.y, t%d.w;", eye, c->texm3x3pad_dst1);
            line("MOV %s.z, %s.w;", eye, dst);
        } else snprintf(eye, sizeof eye, "t%d", c->source_args[1].regnum);
    }
    line("DP3 %s.z, %s, t%d;", dst, dst, c->source_args[0].regnum);
    line("DP3 %s.x, t%d, t%d;", dst, c->texm3x3pad_dst0, c->texm3x3pad_src0);
    line("DP3 %s.y, t%d, t%d;", dst, c->texm3x3pad_dst1, c->texm3x3pad_src1);
    if (reflect) {
        line("MUL %s, %s, %s;", factor, dst, dst);
        line("MUL %s, %s, %s;", inv, dst, eye);
        for (int i = 0; i < 4; ++i) {
            char lane = swizzle_channels[i];
            line("RCP %s.%c, %s.%c;", inv, lane, inv, lane);
        }
        line("MUL %s, %s, %s;", factor, factor, inv);
        line("MUL %s, %s, " TWO4 ";", factor, factor);
        line("MAD %s, %s, %s, -%s;", factor, factor, dst, eye);
    }
    if (sample) {
        int unit = c->dest_arg.regnum;
        const RegisterList *sampler = lookup_sampler(c, unit);
        const char *target = sampler && sampler->index == TEXTURE_TYPE_CUBE ? "CUBE" : "3D";
        line("TEX %s, %s, texture[%d], %s;", dst, reflect ? factor : dst, unit, target);
    } else line("MOV %s.w, " UNIT4 ";", dst);
    finish(c);
}

EMIT(TEXM3X3) { texture_matrix(c, 0, 0, 0); }
EMIT(TEXM3X3TEX) { texture_matrix(c, 1, 0, 0); }
EMIT(TEXM3X3SPEC) { texture_matrix(c, 1, 1, 0); }
EMIT(TEXM3X3VSPEC) { texture_matrix(c, 1, 1, 1); }

#ifdef __GNUC__
#pragma GCC visibility pop
#endif
#endif
