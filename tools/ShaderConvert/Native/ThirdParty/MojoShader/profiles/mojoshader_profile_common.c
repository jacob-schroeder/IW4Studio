#define __MOJOSHADER_INTERNAL__ 1
#include "mojoshader_profile.h"
#include <limits.h>

#ifdef __GNUC__
#pragma GCC visibility push(hidden)
#endif

uint32 ver_ui32(const uint8 major, const uint8 minor)
{
    // Software models compare like minor 1 but still have their own exact version.
    return ((uint32)major << 16) + (minor == 255 ? 1 : minor);
}

int shader_version_exactly(const Context *c, const uint8 maj, const uint8 min)
{
    return maj == c->major_ver && min == c->minor_ver;
}

int shader_version_atleast(const Context *c, const uint8 maj, const uint8 min)
{
    return ver_ui32(maj, min) <= ver_ui32(c->major_ver, c->minor_ver);
}

int shader_version_supported(const uint8 maj, const uint8 min)
{
    return ver_ui32(MAX_SHADER_MAJOR, MAX_SHADER_MINOR) >= ver_ui32(maj, min);
}

int shader_is_vertex(const Context *c) { return c->shader_type == MOJOSHADER_TYPE_VERTEX; }
int shader_is_pixel(const Context *c) { return c->shader_type == MOJOSHADER_TYPE_PIXEL; }

int isfail(const Context *c) { return c->isfail; }

void out_of_memory(Context *c)
{
    c->out_of_memory = 1;
    c->isfail = 1;
}

void failf(Context *c, const char *message, ...)
{
    c->isfail = 1;
    if (!c->out_of_memory) {
        va_list args;
        va_start(args, message);
        errorlist_add_va(c->errors, NULL, c->current_position, message, args);
        va_end(args);
    }
}

void fail(Context *c, const char *reason) { failf(c, "%s", reason); }

void *Malloc(Context *c, const size_t size)
{
    void *block = size > INT_MAX ? NULL : c->malloc((int)size, c->malloc_data);
    if (!block) out_of_memory(c);
    return block;
}

void Free(Context *c, void *block) { c->free(block, c->malloc_data); }

char *StrDup(Context *c, const char *s)
{
    size_t bytes = 1 + strlen(s);
    char *copy = (char *)Malloc(c, bytes);
    if (copy) memcpy(copy, s, bytes);
    return copy;
}

void *MOJOSHADERCALL MallocBridge(int size, void *owner)
{
    return Malloc((Context *)owner, (size_t)size);
}

void MOJOSHADERCALL FreeBridge(void *block, void *owner)
{
    Free((Context *)owner, block);
}

int set_output(Context *c, Buffer **target)
{
    Buffer *stream = *target;
    if (!stream) {
        stream = buffer_create(256, MallocBridge, FreeBridge, c);
        if (!stream) return 0;
        *target = stream;
    }
    c->output = stream;
    return 1;
}

void push_output(Context *c, Buffer **target)
{
    int slot = c->output_stack_len;
    if ((size_t)slot >= STATICARRAYLEN(c->output_stack)) {
        fail(c, "output stack overflow");
        return;
    }
    c->output_stack[slot] = c->output;
    c->indent_stack[slot] = c->indent;
    c->output_stack_len = slot + 1;
    if (set_output(c, target)) c->indent = 0;
}

void pop_output(Context *c)
{
    if (c->output_stack_len <= 0) {
        fail(c, "output stack underflow");
        return;
    }
    int slot = --c->output_stack_len;
    c->indent = c->indent_stack[slot];
    c->output = c->output_stack[slot];
}

void output_blank_line(Context *c)
{
    if (!c->isfail && !buffer_append(c->output, c->endline, (size_t)c->endline_len))
        out_of_memory(c);
}

void output_line(Context *c, const char *format, ...)
{
    if (c->isfail) return;
    if (c->indent > 0) {
        size_t count = (size_t)c->indent;
        char *tabs = buffer_reserve(c->output, count);
        if (!tabs) {
            out_of_memory(c);
            return;
        }
        memset(tabs, '\t', count);
    }
    va_list args;
    va_start(args, format);
    if (!buffer_append_va(c->output, format, args)) out_of_memory(c);
    va_end(args);
    output_blank_line(c);
}

void floatstr(Context *c, char *out, size_t capacity, float value, int decimal)
{
    size_t n = MOJOSHADER_printFloat(out, capacity, value);
    if (n + 2 >= capacity) {
        fail(c, "BUG: internal buffer is too small");
        return;
    }
    char *point = strchr(out, '.');
    if (point) {
        while (n && out[n - 1] == '0') --n;
        if (out + n == point + 1) --n;
        out[n] = 0;
    }
    if (decimal && (!point || out + n == point))
        memcpy(out + n, ".0", 3);
}

int writemask_x(const int m) { return m == 1; }
int writemask_y(const int m) { return m == 2; }
int writemask_xy(const int m) { return m == 3; }
int writemask_xyz(const int m) { return m == 7; }
int writemask_xyzw(const int m) { return m == 15; }

int vecsize_from_writemask(const int m)
{
    int pairs = (m & 5) + ((m >> 1) & 5);
    return (pairs & 3) + (pairs >> 2);
}

void set_dstarg_writemask(DestArgInfo *out, const int mask)
{
    out->writemask = mask;
    out->writemask0 = !!(mask & 1);
    out->writemask1 = !!(mask & 2);
    out->writemask2 = !!(mask & 4);
    out->writemask3 = !!(mask & 8);
}

int replicate_swizzle(const int bits) { return (uint8)bits == (bits & 3) * 0x55; }
int no_swizzle(const int bits) { return bits == 0xe4; }

static uint32 register_key(RegisterType kind, int number)
{
    return ((uint32)kind << 16) | (uint32)number;
}

static RegisterList *locate(RegisterList *node, uint32 key, RegisterList **previous)
{
    for (; node; node = node->next) {
        uint32 id = register_key(node->regtype, node->regnum);
        if (id >= key) return id == key ? node : NULL;
        if (previous) *previous = node;
    }
    return NULL;
}

RegisterList *reglist_find(const RegisterList *head, const RegisterType kind,
                           const int number)
{
    return locate(head->next, register_key(kind, number), NULL);
}

RegisterList *reglist_insert(Context *c, RegisterList *head,
                             const RegisterType kind, const int number)
{
    RegisterList *existing = locate(head->next, register_key(kind, number), &head);
    if (existing) return existing;
    RegisterList *node = (RegisterList *)Malloc(c, sizeof *node);
    if (!node) return NULL;
    memset(node, 0, sizeof *node);
    node->usage = MOJOSHADER_USAGE_UNKNOWN;
    node->regnum = number;
    node->regtype = kind;
    node->next = head->next;
    head->next = node;
    return node;
}

void set_defined_register(Context *c, const RegisterType kind, const int index)
{
    reglist_insert(c, &c->defined_registers, kind, index);
}

RegisterList *set_used_register(Context *c, const RegisterType kind,
                                const int index, const int written)
{
    if (index > 0 && kind == REG_TYPE_COLOROUT) c->have_multi_color_outputs = 1;
    RegisterList *entry = reglist_insert(c, &c->used_registers, kind, index);
    if (written && entry) entry->written = 1;
    return entry;
}

int isscalar(Context *c, const MOJOSHADER_shaderType stage, const RegisterType kind,
             const int index)
{
    if (kind != REG_TYPE_OUTPUT || !(c->uses_fog || c->uses_pointsize))
        return scalar_register(stage, kind, index);
    RegisterList *attr = reglist_find(&c->attributes, kind, index);
    return attr && ((attr->usage == MOJOSHADER_USAGE_FOG && c->uses_fog) ||
                    (attr->usage == MOJOSHADER_USAGE_POINTSIZE && c->uses_pointsize));
}

const char *get_D3D_register_string(Context *c, RegisterType kind, int index,
                                    char *suffix, size_t capacity)
{
    const char *prefix;
    if (capacity) suffix[0] = 0;
    switch (kind) {
        case REG_TYPE_DEPTHOUT: return "oDepth";
        case REG_TYPE_LOOP: return "aL";
        case REG_TYPE_MISCTYPE:
            if (index == MISCTYPE_TYPE_POSITION) return "vPos";
            return index == MISCTYPE_TYPE_FACE ? "vFace" : NULL;
        case REG_TYPE_RASTOUT:
            if (index == RASTOUT_TYPE_POSITION) return "oPos";
            if (index == RASTOUT_TYPE_FOG) return "oFog";
            return index == RASTOUT_TYPE_POINT_SIZE ? "oPts" : NULL;
        case REG_TYPE_ADDRESS:
            prefix = shader_is_vertex(c) ? "a" : "t";
            break;
        case REG_TYPE_OUTPUT:
            prefix = shader_is_vertex(c) && shader_version_atleast(c, 3, 0) ? "o" : "oT";
            break;
        case REG_TYPE_TEMP: prefix = "r"; break;
        case REG_TYPE_INPUT: prefix = "v"; break;
        case REG_TYPE_CONST: prefix = "c"; break;
        case REG_TYPE_CONSTINT: prefix = "i"; break;
        case REG_TYPE_CONSTBOOL: prefix = "b"; break;
        case REG_TYPE_ATTROUT: prefix = "oD"; break;
        case REG_TYPE_COLOROUT: prefix = "oC"; break;
        case REG_TYPE_SAMPLER: prefix = "s"; break;
        case REG_TYPE_LABEL: prefix = "l"; break;
        case REG_TYPE_PREDICATE: prefix = "p"; break;
        default:
            fail(c, "unknown register type");
            return "???";
    }
    snprintf(suffix, capacity, "%u", (unsigned)index);
    return prefix;
}

const char *get_D3D_varname_in_buf(Context *c, RegisterType kind, int index,
                                   char *out, const size_t capacity)
{
    char number[16];
    const char *name = get_D3D_register_string(c, kind, index, number, sizeof number);
    snprintf(out, capacity, "%s%s", name, number);
    return out;
}

const char *get_D3D_varname(Context *c, RegisterType kind, int index)
{
    char name[32];
    return StrDup(c, get_D3D_varname_in_buf(c, kind, index, name, sizeof name));
}

#ifdef __GNUC__
#pragma GCC visibility pop
#endif
