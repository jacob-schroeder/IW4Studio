static void add_attribute_register(Context *c, RegisterType bank, int n, MOJOSHADER_usage usage,
                                   int index, int mask, int flags)
{
    RegisterList *a = reglist_insert(c, &c->attributes, bank, n);
    if (!a) return;
    a->writemask = mask;
    a->misc = flags;
    a->usage = usage;
    a->index = index;
    if (bank == REG_TYPE_OUTPUT) {
        c->uses_fog |= usage == MOJOSHADER_USAGE_FOG;
        c->uses_pointsize |= usage == MOJOSHADER_USAGE_POINTSIZE;
    }
}

static void add_sampler(Context *c, int n, TextureType type, int bump)
{
    RegisterList *r = reglist_insert(c, &c->samplers, REG_TYPE_SAMPLER, n);
    if (!r) return;
    r->misc |= bump;
    r->index = type;
    for (unsigned i = 0; c->samplermap && i < c->samplermap_count; ++i) {
        if (c->samplermap[i].index == n) {
            r->index = TEXTURE_TYPE_2D + c->samplermap[i].type;
            break;
        }
    }
}

static ConstantsList *order_constants(ConstantsList *list)
{
    if (!list || !list->next) return list;
    ConstantsList *mid = list;
    for (ConstantsList *p = list->next; p && p->next; p = p->next->next)
        mid = mid->next;
    ConstantsList *b = order_constants(mid->next);
    mid->next = NULL;
    ConstantsList *a = order_constants(list), **tail = &list;
    while (a && b) {
        ConstantsList **take = a->constant.index <= b->constant.index ? &a : &b;
        *tail = *take;
        *take = (*take)->next;
        tail = &(*tail)->next;
    }
    *tail = a ? a : b;
    return list;
}

static void determine_constants_arrays(Context *c)
{
    if (c->determined_constants_arrays) return;
    c->determined_constants_arrays = 1;
    if (c->constant_count < 2) return;
    c->constants = order_constants(c->constants);
    ConstantsList *base = NULL;
    int end = 0, remaining = c->constant_count, grouped = 0;
    for (ConstantsList *p = c->constants; ; p = p->next) {
        if (p) {
            --remaining;
            if (p->constant.type != MOJOSHADER_UNIFORM_FLOAT) continue;
        }
        if (p && base && p->constant.index == end) {
            // After the first adjacent pair, even isolated float runs are arrays.
            grouped = 1;
        } else {
            if (grouped) {
                VariableList *v = (VariableList *)Malloc(c, sizeof *v);
                if (!v) return;
                v->index = base->constant.index;
                v->count = end - v->index;
                v->type = base->constant.type;
                v->constant = base;
                v->emit_position = -1;
                v->used = 0;
                v->next = c->variables;
                c->variables = v;
            }
            if (!p) break;
            base = p;
        }
        end = p->constant.index + 1;
    }
    if (remaining) fail(c, "BUG: mismatched constant list and count");
}

static void shader_model_1_input_usage(int n, MOJOSHADER_usage *usage, int *index)
{
    *index = n >= 7 && n < 15 ? n - 7 : n == 6 || n == 15 || n == 16;
    if ((unsigned)n < 5) *usage = (MOJOSHADER_usage)n;
    else if (n == 5 || n == 6) *usage = MOJOSHADER_USAGE_COLOR;
    else if (n >= 7 && n < 15) *usage = MOJOSHADER_USAGE_TEXCOORD;
    else if (n == 15) *usage = MOJOSHADER_USAGE_POSITION;
    else if (n == 16) *usage = MOJOSHADER_USAGE_NORMAL;
    else *usage = MOJOSHADER_USAGE_UNKNOWN;
}

static int input_swizzle(Context *c, int n, int channels)
{
    int index;
    MOJOSHADER_usage usage;
    if (c->major_ver < 2) shader_model_1_input_usage(n, &usage, &index);
    else {
        RegisterList *a = reglist_find(&c->attributes, REG_TYPE_INPUT, n);
        if (!a) return channels;
        index = a->index;
        usage = a->usage;
    }
    if (usage != MOJOSHADER_USAGE_UNKNOWN)
        for (unsigned i = 0; i < c->swizzles_count; ++i) {
            const MOJOSHADER_swizzle *x = c->swizzles + i;
            if (x->usage != usage || x->index != (unsigned)index) continue;
            int mapped = 0;
            for (int k = 0; k < 8; k += 2)
                mapped |= x->swizzles[channels >> k & 3] << k;
            return mapped;
        }
    return channels;
}

static RegisterType register_bank(uint32 w)
{
    return (RegisterType)((w >> 8 & 24) + (w >> 28 & 7));
}

static uint32 operand(Context *c, int dest, RegisterType *bank, int *n, int *relative)
{
    uint32 w = le32(c->tokens);
    adjust_token_position(c, 1);
    *bank = register_bank(w);
    *n = w & 2047;
    *relative = w >> 13 & 1;
    if (*bank >= REG_TYPE_CONST2 && *bank <= REG_TYPE_CONST4) {
        *n += (*bank - REG_TYPE_CONST2 + 1) * 2048;
        *bank = REG_TYPE_CONST;
    }
    if (w & 0xc000)
        fail(c, dest ? "Reserved bit #1 in destination token must be zero"
                     : "Reserved bits #1 in source token must be zero");
    if (!(w >> 31))
        failf(c, "Reserved bit #2 in %s token must be one", dest ? "destination" : "source");
    return w;
}

static int destination(Context *c)
{
    if (!c->tokencount) {
        fail(c, "Out of tokens in destination parameter");
        return 0;
    }
    DestArgInfo *d = &c->dest_arg;
    d->token = c->tokens;
    uint32 w = operand(c, 1, &d->regtype, &d->regnum, &d->relative);
    int shift = d->result_shift = w >> 24 & 15;
    int mod = d->result_mod = w >> 20 & 15;
    d->orig_writemask = w >> 16 & 15;
    set_dstarg_writemask(d, isscalar(c, c->shader_type, d->regtype, d->regnum) ? 1 : d->orig_writemask);

    if (d->relative) {
        if (!shader_is_vertex(c)) fail(c, "Relative addressing in non-vertex shader");
        if (c->major_ver < 3) fail(c, "Relative addressing in vertex shader version < 3.0");
        if (!c->ignores_ctab && !c->ctab.have_ctab)
            fail(c, "relative addressing unsupported without a CTAB");
        fail(c, "Relative addressing of dest tokens is unsupported");
        return 2;
    }
    int pixel = shader_is_pixel(c);
    if (shift) {
        if (!pixel) fail(c, "Result shift scale in non-pixel shader");
        if (c->major_ver >= 2) fail(c, "Result shift scale in pixel shader version >= 2.0");
        if (shift > 3 && shift < 13) fail(c, "Result shift scale isn't 1 to 3, or 13 to 15.");
    }
    if (!pixel && (mod & MOD_PP)) fail(c, "Partial precision result mod in non-pixel shader");
    if (mod & MOD_CENTROID) {
        if (!pixel) fail(c, "Centroid result mod in non-pixel shader");
        else if (!c->centroid_allowed) fail(c, "Centroid modifier not allowed here");
    }
    if (d->regtype > REG_TYPE_MAX) fail(c, "Register type is out of range");
    if (!c->isfail) set_used_register(c, d->regtype, d->regnum, 1);
    return 1;
}

static int relative_source(Context *c, SourceArgInfo *s)
{
    if (!c->tokencount) {
        fail(c, "Out of tokens in relative source parameter");
        s->relative = 0;
        return 0;
    }
    int pixel = shader_is_pixel(c);
    if (pixel && c->major_ver < 3) fail(c, "Relative addressing in pixel shader version < 3.0");
    int extra = c->major_ver >= 2;
    uint32 w = extra ? le32(c->tokens) : 0xb0000000; // SM1 implies a0.x
    if (extra) adjust_token_position(c, 1);
    RegisterType bank = s->relative_regtype = register_bank(w);
    int n = s->relative_regnum = w & 2047;
    s->relative_component = w >> 16 & 3;
    if (!(w >> 31)) fail(c, "bit #31 in relative address must be set");
    if (w & 0xf00e000) fail(c, "relative address reserved bit must be zero");
    if (bank != REG_TYPE_LOOP && bank != REG_TYPE_ADDRESS)
        fail(c, "invalid register for relative address");
    if (n) fail(c, "invalid register for relative address");
    if (bank != REG_TYPE_LOOP && !replicate_swizzle((uint8)(w >> 16)))
        fail(c, "relative address needs replicate swizzle");

    if (s->regtype == REG_TYPE_INPUT) {
        if (pixel || c->major_ver < 3)
            fail(c, "relative addressing of input registers not supported in this shader model");
        c->have_relative_input_registers = 1;
    } else if (s->regtype != REG_TYPE_CONST) fail(c, "relative addressing of invalid register");
    else if (!c->ignores_ctab) {
        if (!c->ctab.have_ctab) fail(c, "relative addressing unsupported without a CTAB");
        else {
            determine_constants_arrays(c);
            for (VariableList *v = c->variables; v; v = v->next) {
                int pos = s->regnum - v->index;
                if (pos < 0 || pos >= v->count) continue;
                s->relative_array = v;
                v->used = 1;
                set_used_register(c, bank, n, 0);
                return extra;
            }
            fail(c, "relative addressing of indeterminate array");
        }
    }
    return extra;
}

static int boolean_source(RegisterType bank)
{
    return bank == REG_TYPE_CONSTBOOL || bank == REG_TYPE_PREDICATE;
}

static int source(Context *c, SourceArgInfo *s)
{
    if (!c->tokencount) {
        fail(c, "Out of tokens in source parameter");
        return 0;
    }
    s->token = c->tokens;
    uint32 w = operand(c, 0, &s->regtype, &s->regnum, &s->relative);
    SourceMod mod = s->src_mod = (SourceMod)(w >> 24 & 15);
    int lanes = (uint8)(w >> 16);
    if (c->swizzles_count && s->regtype == REG_TYPE_INPUT)
        lanes = input_swizzle(c, s->regnum, lanes);
    s->swizzle = lanes;
    s->swizzle_x = lanes & 3;
    s->swizzle_y = lanes >> 2 & 3;
    s->swizzle_z = lanes >> 4 & 3;
    s->swizzle_w = lanes >> 6 & 3;
    int extra = s->relative ? relative_source(c, s) : 0;
    if (mod >= SRCMOD_TOTAL) fail(c, "Unknown source modifier");
    else if (c->major_ver >= 2) {
        if (mod >= SRCMOD_BIAS && mod <= SRCMOD_DW) fail(c, "illegal source mod for this Shader Model.");
        if (mod == SRCMOD_NOT && !boolean_source(s->regtype)) fail(c, "NOT only allowed on bool registers.");
    }
    if (!c->isfail) {
        RegisterList *r = set_used_register(c, s->regtype, s->regnum, 0);
        if (r && !r->written && s->regtype == REG_TYPE_TEMP)
            failf(c, "Temp register r%d used uninitialized", s->regnum);
    }
    return extra + 1;
}

enum {
    check_none,
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define INSTRUCTION(...)
#define INSTRUCTION_STATE(op,...) check_##op,
#include "mojoshader_internal.h"
};

enum {
    args_NULL, args_S, args_SS, args_D, args_DS, args_DSS, args_DSSS, args_DSSSS,
    args_SINCOS, args_TEXLD, args_TEXCRD, args_DCL, args_DEF, args_DEFI, args_DEFB
};

typedef struct {
    const char *name;
    MOJOSHADER_shaderType stage;
    int form, cost, mask, check;
} OpSpec;

static const OpSpec d3d_ops[] = {
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define INSTRUCTION(op,n,c,f,s,m) { n,s,args_##f,c,m,check_none },
#define INSTRUCTION_STATE(op,n,c,f,s,m) { n,s,args_##f,c,m,check_##op },
#include "mojoshader_internal.h"
};

static void declaration(Context *c)
{
    uint32 w = c->tokencount ? le32(c->tokens) : 0;
    if (!(w >> 31)) fail(c, "Bit #31 in DCL token must be one");
    if (c->tokencount) adjust_token_position(c, 1);
    c->centroid_allowed = 1;
    destination(c);
    c->centroid_allowed = 0;
    DestArgInfo *d = &c->dest_arg;
    if (d->result_shift) fail(c, "shift scale in DCL");
    if (d->relative) fail(c, "relative addressing in DCL");

    int pixel = shader_is_pixel(c), vs = shader_is_vertex(c);
    int modern = c->major_ver >= 3;
    RegisterType bank = d->regtype;
    int n = d->regnum;
    uint32 mask = 0, usage = w & 15, index = w >> 16 & 15;
    if (bank == REG_TYPE_SAMPLER && (pixel ? c->major_ver >= 2 : vs && modern)) {
        mask = pixel ? 0x07ffffff : 0x0fffffff;
        uint32 dim = c->dwords[0] = w >> 27 & 15;
        if (dim < TEXTURE_TYPE_2D || dim > TEXTURE_TYPE_VOLUME)
            fail(c, pixel ? "unknown sampler texture type" : "Unknown sampler texture type");
    } else if (pixel && c->major_ver == 2 && (bank == REG_TYPE_INPUT || bank == REG_TYPE_TEXTURE)) {
        mask = 0x7fffffff;
        c->dwords[0] = bank == REG_TYPE_INPUT ? MOJOSHADER_USAGE_COLOR : MOJOSHADER_USAGE_TEXCOORD;
        c->dwords[1] = n;
    } else if (pixel && modern && bank == REG_TYPE_MISCTYPE) {
        c->dwords[0] = (uint32)MOJOSHADER_USAGE_UNKNOWN;
        if (n == MISCTYPE_TYPE_FACE || n == MISCTYPE_TYPE_POSITION) mask = 0x7fffffff;
        if (n == MISCTYPE_TYPE_FACE) {
            if (d->orig_writemask != 15) fail(c, "DCL face writemask must be full");
            if (d->result_mod) fail(c, "DCL face result modifier must be zero");
            if (d->result_shift) fail(c, "DCL face shift scale must be zero");
        }
    } else if ((vs && shader_version_atleast(c,1,1) && bank == REG_TYPE_INPUT) ||
               (modern && ((bank == REG_TYPE_TEXTURE && (pixel || vs)) ||
                           (pixel && bank == REG_TYPE_INPUT) || (vs && bank == REG_TYPE_OUTPUT)))) {
        mask = 0x7ff0ffe0;
        c->dwords[0] = usage;
        c->dwords[1] = index;
        if (bank == REG_TYPE_TEXTURE) {
            if (usage == MOJOSHADER_USAGE_TEXCOORD) {
                if (index > 7) fail(c, "DCL texcoord usage must have 0-7 index");
            } else if (usage == MOJOSHADER_USAGE_COLOR) {
                if (index) failf(c, "DCL %s usage must have 0 index", pixel ? "color" : "texcoord");
            } else fail(c, "Invalid DCL texture usage");
        }
    }
    if (!mask) fail(c, "invalid DCL register type for this shader model");
    if (w & mask) fail(c, "reserved bits in DCL dword aren't zero");
}

static RegisterType constant_bank(int form)
{
    return form == args_DEF ? REG_TYPE_CONST :
           form == args_DEFI ? REG_TYPE_CONSTINT : REG_TYPE_CONSTBOOL;
}

static int parameters(Context *c, const OpSpec *op)
{
    int form = op->form;
    if (form == args_DCL) {
        declaration(c);
        return 3;
    }
    if (form >= args_DEF) {
        destination(c);
        if (c->dest_arg.regtype != constant_bank(form))
            failf(c, "%s using non-CONST%s register", op->name,
                  form == args_DEF ? "" : form == args_DEFI ? "ING" : "BOOL");
        if (c->dest_arg.relative) failf(c, "relative addressing in %s", op->name);
        int count = form == args_DEFB ? 1 : 4;
        for (int i = 0; i < count && (unsigned)i < c->tokencount; ++i)
            c->dwords[i] = le32(c->tokens + i);
        if (count == 1) c->dwords[0] = !!c->dwords[0];
        return 2 + count;
    }
    if (form == args_SINCOS) form = c->major_ver >= 3 ? args_DS : args_DSSS;
    if (form == args_TEXLD || form == args_TEXCRD)
        form = form == args_TEXLD && c->major_ver >= 2 ? args_DSS :
               shader_version_atleast(c,1,4) ? args_DS : args_D;

    int consumed = 1;
    if (form >= args_D) {
        consumed += destination(c);
        form -= args_D;
    }
    for (int i = 0; i < form; ++i) consumed += source(c, c->source_args + i);
    return consumed;
}

static void define_register(Context *c, const OpSpec *op)
{
    DestArgInfo *d = &c->dest_arg;
    RegisterType bank = d->regtype;
    int n = d->regnum, form = op->form;
    if (c->instruction_count) {
        failf(c, "%s token must come before any instructions", op->name);
        if (form != args_DCL) return;
    } else if (form == args_DCL) {
        if (!shader_is_pixel(c) && !shader_is_vertex(c)) {
            fail(c, "unsupported shader type.");
            return;
        }
        if (bank == REG_TYPE_SAMPLER) add_sampler(c, n, (TextureType)c->dwords[0], 0);
        else {
            MOJOSHADER_usage usage = (MOJOSHADER_usage)c->dwords[0];
            if (usage >= MOJOSHADER_USAGE_TOTAL) {
                fail(c, "unknown DCL usage");
                return;
            }
            add_attribute_register(c, bank, n, usage, c->dwords[1], d->writemask, d->result_mod);
        }
    } else {
        if (bank != constant_bank(form)) {
            failf(c, "%s token using invalid register", op->name);
            return;
        }
        ConstantsList *p = (ConstantsList *)Malloc(c, sizeof *p);
        if (!p) return;
        p->constant.type = form == args_DEF ? MOJOSHADER_UNIFORM_FLOAT :
                           form == args_DEFI ? MOJOSHADER_UNIFORM_INT : MOJOSHADER_UNIFORM_BOOL;
        p->constant.index = n;
        memcpy(&p->constant.value, c->dwords, sizeof c->dwords);
        p->next = c->constants;
        c->constants = p;
        ++c->constant_count;
    }
    set_defined_register(c, bank, n);
}

static void check_jump(Context *c, const OpSpec *op)
{
    SourceArgInfo *s = c->source_args;
    int label = op->check == check_LABEL, n = s->regnum;
    if (op->check == check_CALLNZ && !boolean_source(s[1].regtype))
        fail(c, "CALLNZ argument isn't constbool or predicate register");
    if (label && c->previous_opcode != OPCODE_RET) fail(c, "LABEL not followed by a RET");
    if (s->regtype != REG_TYPE_LABEL) failf(c, "%s with a non-label register specified", op->name);
    if (c->major_ver < 2) failf(c, "%s not supported in Shader Model 1", op->name);
    if (n > 2047 && shader_version_atleast(c,2,255)) fail(c, "label register number must be <= 2047");
    if (n > 15) fail(c, "label register number must be <= 15");
    if (label) {
        set_defined_register(c, REG_TYPE_LABEL, n);
        return;
    }
    RegisterList *r = reglist_find(&c->used_registers, REG_TYPE_LABEL, n);
    int nested = c->loops > 0 ? 1 : -1;
    if (!r) fail(c, "Invalid label for CALL");
    else if (r->misc && r->misc != nested)
        failf(c, "CALL to this label must%s be wrapped in LOOP/ENDLOOP", nested > 0 ? "" : " not");
    else r->misc = nested;
}

static void legacy_texture(Context *c, const OpSpec *op)
{
    int k = op->check;
    int bump = k == check_TEXBEM || k == check_TEXBEML;
    int pad = k == check_TEXM3X2PAD || k == check_TEXM3X3PAD;
    int xy = k == check_TEXM3X2TEX;
    int dest = c->dest_arg.regnum, src = c->source_args[0].regnum;
    const char *name = op->name;
    if (!shader_version_atleast(c,1,2)) {
        if (k == check_TEXM3X3) fail(c, "TEXM3X3 opcode not available in Shader Model 1.1");
        if (bump && c->source_args[0].src_mod == SRCMOD_SIGN)
            failf(c, "%s forbids _bx2 on source reg before ps_1_2", name);
    }
    if (shader_version_atleast(c,1,4))
        failf(c, "%s opcode not available after Shader Model 1.3", k == check_TEXM3X3PAD ? "TEXM3X2TEX" : name);
    if (!pad && !bump && (xy ? c->texm3x2pad_dst0 : c->texm3x3pad_dst1) == -1)
        failf(c, "%s opcode without matching %s", name, xy ? "TEXM3X2PAD" : "TEXM3X3PADs");
    if (c->dest_arg.regtype != REG_TYPE_TEXTURE)
        failf(c, "%s destination must be a texture register", name);
    if (c->source_args[0].regtype != REG_TYPE_TEXTURE)
        failf(c, "%s source must be a texture register", name);
    if (src >= dest) failf(c, "%s dest must be a higher register than source", name);

    if (!pad && k != check_TEXM3X3)
        add_sampler(c, dest, bump || xy ? TEXTURE_TYPE_2D : TEXTURE_TYPE_CUBE, bump);
    add_attribute_register(c, REG_TYPE_TEXTURE, dest, MOJOSHADER_USAGE_TEXCOORD, dest, 15, 0);
    add_attribute_register(c, REG_TYPE_TEXTURE, src, MOJOSHADER_USAGE_TEXCOORD, src, 15, 0);
    if (bump) return;
    if (k == check_TEXM3X2PAD) {
        c->texm3x2pad_src0 = src;
        c->texm3x2pad_dst0 = dest;
    } else if (pad) {
        if (c->texm3x3pad_dst0 < 0) {
            c->texm3x3pad_src0 = src;
            c->texm3x3pad_dst0 = dest;
        } else if (c->texm3x3pad_dst1 < 0) {
            c->texm3x3pad_src1 = src;
            c->texm3x3pad_dst1 = dest;
        }
    } else {
        c->reset_texmpad = 1;
        RegisterList *r = reglist_find(&c->samplers, REG_TYPE_SAMPLER, dest);
        if (xy) {
            if (!r || r->index != TEXTURE_TYPE_2D) fail(c, "TEXM3X2TEX needs a 2D sampler");
        } else if (!r || (r->index != TEXTURE_TYPE_VOLUME && r->index != TEXTURE_TYPE_CUBE))
            failf(c, "%s needs a 3D or Cubemap sampler", name);
        if (k == check_TEXM3X3SPEC && c->source_args[1].regtype != REG_TYPE_CONST)
            fail(c, "TEXM3X3SPEC final arg must be a constant register");
    }
}

static void texture_load(Context *c, int lod)
{
    const SourceArgInfo *s = c->source_args;
    if (lod) {
        if (c->major_ver < 3) fail(c, "TEXLDL in version < Shader Model 3.0");
        else if (s[1].regtype != REG_TYPE_SAMPLER) fail(c, "TEXLDL src1 must be sampler register");
        else if (s[1].regnum == TEXTURE_TYPE_CUBE) c->instruction_count += 3;
    } else if (c->major_ver >= 2) {
        if (s[0].src_mod) fail(c, "TEXLD src0 must have no modifiers");
        else if (s[1].regtype != REG_TYPE_SAMPLER) fail(c, "TEXLD src1 must be sampler register");
        else if (s[1].src_mod) fail(c, "TEXLD src1 must have no modifiers");
        else if (c->instruction_controls > CONTROL_TEXLDB) fail(c, "TEXLD has unknown control bits");
        if (c->major_ver < 3) {
            if (!no_swizzle(s[0].swizzle)) fail(c, "TEXLD src0 must not swizzle");
            else if (!no_swizzle(s[1].swizzle)) fail(c, "TEXLD src1 must not swizzle");
        }
        if (s[1].regnum == TEXTURE_TYPE_CUBE) c->instruction_count += 3;
    } else if (!shader_version_atleast(c,1,4)) {
        if (c->dest_arg.regtype != REG_TYPE_TEXTURE) fail(c, "TEX param must be a texture register");
        add_sampler(c, c->dest_arg.regnum, TEXTURE_TYPE_2D, 0);
    }
}

static void validate_operands(Context *c, const OpSpec *op)
{
    SourceArgInfo *s = c->source_args;
    DestArgInfo *d = &c->dest_arg;
    int mask = d->writemask, sat = d->result_mod & MOD_SATURATE;
    const char *name = op->name;
    int k = op->check;
    switch (k) {
    case check_DCL: case check_DEF: case check_DEFI: case check_DEFB:
        define_register(c, op);
        break;
    case check_M4X4: case check_M4X3: case check_M3X4: case check_M3X3: case check_M3X2:
        if (mask != op->mask)
            failf(c, "%s writemask must be %s", name, k == check_M4X4 ? "full" :
                  op->mask == 3 ? ".xy" : op->mask == 7 ? ".xyz" : ".xyzw");
        for (int r = 2; r <= op->cost; ++r) {
            s[r] = s[r-1];
            ++s[r].regnum;
            set_used_register(c, s[r].regtype, s[r].regnum, 0);
        }
        break;
    case check_FRC:
        if (sat) fail(c, "FRC destination can't use saturate modifier");
        else if (c->major_ver < 2 && mask != 2 && mask != 3)
            fail(c, "FRC writemask must be .y or .xy for shader model 1.x");
        break;
    case check_MOVA:
        if (d->regtype != REG_TYPE_ADDRESS) fail(c, "MOVA argument isn't address register");
        break;
    case check_SETP:
        if (d->regtype != REG_TYPE_PREDICATE) fail(c, "SETP argument isn't predicate register");
        break;
    case check_RCP: case check_RSQ:
        if (!replicate_swizzle(s->swizzle)) failf(c, "%s without replicate swizzle", name);
        break;
    case check_DP2ADD: case check_LOG: case check_LOGP: case check_POW: case check_IFC: {
        int start = k == check_DP2ADD ? 2 : 0;
        int last = k == check_IFC || k == check_POW ? 1 : start;
        for (int i = start; i <= last; ++i)
            if (!replicate_swizzle(s[i].swizzle)) {
                failf(c, "%s src%d must have replicate swizzle", k == check_IFC ? "IFC" : name, i);
                break;
            }
        break;
    }
    case check_SINCOS:
        if (mask < 1 || mask > 3) fail(c, "SINCOS write mask must be .x or .y or .xy");
        else if (!replicate_swizzle(s->swizzle)) fail(c, "SINCOS src0 must have replicate swizzle");
        else if (sat) fail(c, "SINCOS destination can't use saturate modifier");
        else if (c->major_ver < 3) {
            if (s[1].regtype != REG_TYPE_CONST) fail(c, "SINCOS src1 must be constfloat");
            else if (s[2].regtype != REG_TYPE_CONST) fail(c, "SINCOS src2 must be constfloat");
            else if (s[1].regnum == s[2].regnum) fail(c, "SINCOS src1 and src2 must be different registers");
        }
        break;
    case check_CMP: case check_DP4:
        if (k == check_CMP) ++c->cmps;
        if (!shader_version_atleast(c,1,4)) {
            ++c->instruction_count;
            if (k != check_CMP) break;
            if (c->cmps > 3) fail(c, "only 3 CMP instructions allowed in this shader model");
            for (int i = 0; i < 3; ++i)
                if (d->regnum == s[i].regnum && d->regtype == s[i].regtype)
                    fail(c, "CMP dest can't match sources in this shader model");
        }
        break;
    case check_CND:
        if (c->major_ver >= 2) fail(c, "CND not allowed in this shader model");
        else if (!shader_version_atleast(c,1,4) &&
                 (s->regtype != REG_TYPE_TEMP || s->regnum || s->swizzle != 255))
            fail(c, "CND src must be r0.a in this shader model");
        break;
    case check_CALL: case check_CALLNZ: case check_LABEL:
        check_jump(c, op);
        break;
    case check_RET:
        if (c->loops > 0) fail(c, "LOOP without ENDLOOP");
        if (c->reps > 0) fail(c, "REP without ENDREP");
        break;
    case check_LOOP:
        if (s->regtype != REG_TYPE_LOOP) fail(c, "LOOP argument isn't loop register");
        else if (s[1].regtype != REG_TYPE_CONSTINT) fail(c, "LOOP argument isn't constint register");
        else ++c->loops;
        break;
    case check_REP:
        if (s->regtype != REG_TYPE_CONSTINT) fail(c, "REP argument isn't constint register");
        if (++c->reps > c->max_reps) c->max_reps = c->reps;
        break;
    case check_ENDLOOP:
        if (--c->loops < 0) fail(c, "ENDLOOP without LOOP");
        break;
    case check_ENDREP:
        if (--c->reps < 0) fail(c, "ENDREP without REP");
        break;
    case check_IF:
        if (!boolean_source(s->regtype)) fail(c, "IF src0 must be CONSTBOOL or PREDICATE");
        break;
    case check_BREAKP: case check_BREAKC: case check_BREAK:
        if (k == check_BREAKP && s->regtype != REG_TYPE_PREDICATE)
            fail(c, "BREAKP argument isn't predicate register");
        else if (k == check_BREAKP && !replicate_swizzle(s->swizzle))
            fail(c, "BREAKP without replicate swizzle");
        else if (k == check_BREAKC && !replicate_swizzle(s->swizzle))
            fail(c, "BREAKC src1 must have replicate swizzle");
        else if (k == check_BREAKC && !replicate_swizzle(s[1].swizzle))
            fail(c, "BREAKC src2 must have replicate swizzle");
        else if (!c->loops && !c->reps)
            failf(c, "%s outside LOOP/ENDLOOP or REP/ENDREP", k == check_BREAKC ? "BREAKC" : name);
        break;
    case check_TEXCRD:
        if (c->major_ver >= 2) fail(c, "TEXCRD in Shader Model >= 2.0");
        break;
    case check_TEXKILL:
        if (mask != 15) fail(c, "TEXKILL writemask must be .xyzw");
        else if (d->regtype != REG_TYPE_TEMP && d->regtype != REG_TYPE_TEXTURE)
            fail(c, "TEXKILL must use a temp or texture register");
        break;
    case check_TEXLD: case check_TEXLDL:
        texture_load(c, k == check_TEXLDL);
        break;
    case check_TEXBEM: case check_TEXBEML: case check_TEXM3X2PAD: case check_TEXM3X2TEX:
    case check_TEXM3X3PAD: case check_TEXM3X3: case check_TEXM3X3SPEC:
    case check_TEXM3X3TEX: case check_TEXM3X3VSPEC:
        legacy_texture(c, op);
        break;
    }
}

static int parse_instruction_token(Context *c)
{
    uint32 token = le32(c->tokens);
    unsigned id = token & 0xffff, encoded = 1 + (token >> 24 & 15);
    if (id >= STATICARRAYLEN(d3d_ops)) return 0;
    const OpSpec *op = d3d_ops + id;
    if (token >> 31) fail(c, "instruction token high bit must be zero.");
    if (!op->name) {
        fail(c, "Unknown opcode.");
        return encoded;
    }
    c->coissue = token >> 30 & 1;
    if (c->coissue) {
        if (!shader_is_pixel(c)) fail(c, "coissue instruction on non-pixel shader");
        if (c->major_ver >= 2) fail(c, "coissue instruction in Shader Model >= 2.0");
    }
    if (!(op->stage & c->shader_type))
        failf(c, "opcode '%s' not available in this shader type.", op->name);
    c->instruction_controls = (uint8)(token >> 16);
    c->predicated = token >> 28 & 1;
    memset(c->dwords, 0, sizeof c->dwords);
    uint32 before = c->tokencount;
    adjust_token_position(c, 1);
    unsigned words = parameters(c, op);
    if (c->predicated) {
        SourceArgInfo *p = &c->predicate_arg;
        source(c, p);
        ++words;
        if (p->regtype != REG_TYPE_PREDICATE) fail(c, "Predicated instruction but not predicate register!");
        if (p->src_mod && p->src_mod != SRCMOD_NOT) fail(c, "Predicated instruction register is not NONE or NOT");
        if (!no_swizzle(p->swizzle) && !replicate_swizzle(p->swizzle))
            fail(c, "Predicated instruction register has wrong swizzle");
        if (p->relative) fail(c, "relative addressing in predicated token");
    }
    // State and emitter diagnostics carry the opcode's byte offset.
    adjust_token_position(c, -(int)(before - c->tokencount));
    if (op->check) validate_operands(c, op);
    c->instruction_count += op->cost;
    if (!c->isfail) dispatch[id][c->profileid](c);
    if (c->reset_texmpad) reset_pads(c);
    c->scratch_registers = 0;
    c->previous_opcode = id;

    if (c->major_ver < 2) {
        if (encoded != 1) fail(c, "instruction token count must be zero");
    } else if (encoded != words) {
        failf(c, "wrong token count (%u, not %u) for opcode '%s'.", words, encoded, op->name);
        return encoded;
    }
    return words;
}
