#define __MOJOSHADER_INTERNAL__ 1
#include "mojoshader_profile.h"

#if SUPPORT_PROFILE_BYTECODE
#ifdef __GNUC__
#pragma GCC visibility push(hidden)
#endif

const char *get_BYTECODE_varname(Context *c, RegisterType bank, int number)
{
    return get_D3D_varname(c, bank, number);
}

const char *get_BYTECODE_const_array_varname(Context *c, int base, int size)
{
    char symbol[48];
    snprintf(symbol, sizeof symbol, "c_array_%d_%d", base, size);
    return StrDup(c, symbol);
}

void emit_BYTECODE_start(Context *c, const char *name)
{
    (void)name;
    c->ignores_ctab = 1;
}

void emit_BYTECODE_finalize(Context *c)
{
    if (!set_output(c, &c->mainline)) return;
    size_t words = (size_t)(c->tokens - c->orig_tokens);
    if (words > SIZE_MAX / sizeof *c->tokens ||
        !buffer_append(c->output, c->orig_tokens, words * sizeof *c->tokens))
        out_of_memory(c);
}

// Only finalize writes bytes, after the parser has validated the stream.
#define MOJOSHADER_DO_INSTRUCTION_TABLE 1
#define MOJOSHADER_UNIQUE_OPCODES
#define INSTRUCTION(op,...) void emit_BYTECODE_##op(Context *c) { (void)c; }
#define INSTRUCTION_STATE INSTRUCTION
#include "../mojoshader_internal.h"

void emit_BYTECODE_end(Context *c) { (void)c; }
void emit_BYTECODE_phase(Context *c) { (void)c; }
void emit_BYTECODE_array(Context *c, VariableList *array) { (void)c; (void)array; }

void emit_BYTECODE_const_array(Context *c, const ConstantsList *list, int start, int count)
{
    (void)c; (void)list; (void)start; (void)count;
}

void emit_BYTECODE_global(Context *c, RegisterType bank, int number)
{
    (void)c; (void)bank; (void)number;
}

void emit_BYTECODE_uniform(Context *c, RegisterType bank, int number, const VariableList *array)
{
    (void)c; (void)bank; (void)number; (void)array;
}

void emit_BYTECODE_sampler(Context *c, int unit, TextureType type, int bem)
{
    (void)c; (void)unit; (void)type; (void)bem;
}

void emit_BYTECODE_attribute(Context *c, RegisterType bank, int number, MOJOSHADER_usage usage,
                             int index, int mask, int flags)
{
    (void)c; (void)bank; (void)number; (void)usage; (void)index; (void)mask; (void)flags;
}

#ifdef __GNUC__
#pragma GCC visibility pop
#endif
#endif
