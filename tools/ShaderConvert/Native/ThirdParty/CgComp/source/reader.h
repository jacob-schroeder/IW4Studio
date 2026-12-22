#pragma once
#include "fpparser.h"
#include "vpparser.h"

namespace assembly {
using Ins = struct nvfx_insn;
using Src = struct nvfx_src;
using Reg = struct nvfx_reg;

inline bool starts(const char *s, const char *prefix) {
    return strncmp(s, prefix, strlen(prefix)) == 0;
}

inline const char *number(const char *s, s32 &value) {
    value = atoi(s);
    return s + strspn(s, "0123456789");
}

inline const char *mask(const char *s, u8 *bits, bool fragment) {
    if (!s || *s != '.') return s;
    ++s;
    *bits = 0;
    for (int k = 0; k != 4; ++k) {
        if (*s != "xyzw"[k]) continue;
        *bits |= fragment ? 1 << k : 8 >> k;
        ++s;
    }
    return s;
}

struct Binding { const char *name; int index; };
const char *match(const char *s, s32 &index, std::initializer_list<Binding> bindings);
int semantic(const char *s, std::initializer_list<Binding> bindings);
char *take(char *&cursor, const char *delimiters);
}

struct CParser::Reader {
    CParser &p;
    std::list<oparam> *outputs;
    char *args;
    assembly::Ins ins;

    int run(const char *text);
    void line(char *s);
    void vertex(const char *name, const char *suffix, int count);
    void fragment(const char *name, const char *suffix, int count);
    void declareOutput(char *s, bool half);
    const char *result(const char *s, assembly::Reg &r, bool aliases);
    const char *input(const char *s, s32 &index);
    const char *relative(const char *s, assembly::Src &src);
    void destination(const char *s);
    void source(const char *s, int slot);
    const char *next() { return p.SkipSpaces(assembly::take(args, ",")); }
};
