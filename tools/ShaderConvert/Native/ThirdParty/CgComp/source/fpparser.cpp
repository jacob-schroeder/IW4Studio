#include "reader.h"

using namespace assembly;
using std::runtime_error;
using std::string;

CFPParser::CFPParser() {
    m_pInstructions = new Ins[MAX_NV_FRAGMENT_PROGRAM_INSTRUCTIONS];
}

CFPParser::~CFPParser() = default;

int CFPParser::Parse(const char *str) {
    return Reader{*this, &m_lOParameters, nullptr, {}}.run(str);
}

const char *CFPParser::ParseOutputMask(const char *token, u8 *bits) {
    return mask(token, bits, true);
}

s32 CFPParser::ConvertInputReg(const char *token) {
    if (!strncasecmp(token,"TEX",3) && token[3] >= '0' && token[3] <= '7' && !token[4])
        return token[3] - '0' + 4;
    return semantic(token, {{"WPOS",0},{"COL0",1},{"COL1",2},{"FOGC",3}});
}

void CParser::Reader::declareOutput(char *s, bool half) {
    auto alias = take(s, " =");
    auto target = p.SkipSpaces(take(s, "="));
    if (!alias || !target) throw runtime_error("Incomplete fragment output declaration.");
    Reg r{};
    auto end = result(target, r, false);
    if (!end || *p.SkipSpaces(end)) throw runtime_error("Unsupported fragment output declaration.");
    outputs->push_back({alias, r.index, u8(half || r.is_fp16)});
}

static int precisionLimit(u8 op) {
    switch (op) {
        case OPCODE_ABS: case OPCODE_ADD: case OPCODE_DP2: case OPCODE_DP2A:
        case OPCODE_DP3: case OPCODE_DP4: case OPCODE_DPH: case OPCODE_FLR: case OPCODE_FRC:
        case OPCODE_LRP: case OPCODE_MAD: case OPCODE_MAX: case OPCODE_MIN: case OPCODE_MOV:
        case OPCODE_MUL: case OPCODE_SEQ: case OPCODE_SFL: case OPCODE_SGE: case OPCODE_SGT:
        case OPCODE_SLE: case OPCODE_SLT: case OPCODE_SNE: case OPCODE_STR: case OPCODE_SUB:
            return FIXED12;
        case OPCODE_CMP: case OPCODE_TEX: case OPCODE_TXB: case OPCODE_TXD:
        case OPCODE_TXL: case OPCODE_TXP: case OPCODE_UP2H: case OPCODE_UP2US:
        case OPCODE_UP4B: case OPCODE_UP4UB:
            return FLOAT32;
        default: return FLOAT16;
    }
}

void CParser::Reader::fragment(const char *name, const char *suffix, int count) {
    bool loop = ins.op == OPCODE_BGNREP || ins.op == OPCODE_BGNLOOP;
    bool modifiers = count && !loop && !starts(name,"PK");
    switch (*suffix) {
        case 'R': ++suffix; break;
        case 'H': ++suffix; ins.precision = FLOAT16; break;
        case 'X': ++suffix; ins.precision = FIXED12; break;
    }
    if (*suffix == 'C') {
        ++suffix;
        ins.cc_update = 1;
    }
    if (!strcmp(suffix, "_SAT")) {
        suffix += 4;
        ins.sat = 1;
    }
    if (*suffix || (modifiers ? ins.precision > precisionLimit(ins.op)
                              : ins.precision || ins.cc_update || ins.sat))
        throw runtime_error(string("Unsupported fragment opcode or declaration: ") + name);
    if (p.m_nInstructions >= MAX_NV_FRAGMENT_PROGRAM_INSTRUCTIONS)
        throw runtime_error("Too many fragment instructions.");
    if (ins.op == OPCODE_END) {
        if (args && *args) throw runtime_error("Unexpected fragment END operand.");
        return;
    }
    if (ins.op == OPCODE_XPD) ins.op = OPCODE_X2D;
    if (loop || !count) ins.dst.index = 63;
    else destination(next());
    if (!count) {
        auto condition = next();
        switch (ins.op) {
            case OPCODE_ELSE: case OPCODE_ENDIF: case OPCODE_ENDLOOP: case OPCODE_ENDREP:
                if (condition && *condition) throw runtime_error("Unexpected fragment operand.");
                return;
        }
        if (!condition || !*condition) throw runtime_error("Missing fragment condition operand.");
        if (ins.op == OPCODE_KIL) {
            if (strchr("RHc+-|", *condition) || starts(condition, "f[") || starts(condition, "fragment."))
                return source(condition, 0);
            ins.op = OPCODE_KIL_NV;
        }
        bool wrapped = *condition == '(';
        auto end = p.ParseCond(condition + wrapped, &ins);
        if (wrapped && *end++ != ')') throw runtime_error("Unterminated fragment condition.");
        if (*p.SkipSpaces(end)) throw runtime_error("Unsupported fragment condition suffix.");
        return;
    }
    if (ins.op == OPCODE_DIV) throw runtime_error("Unsupported fragment instruction operands.");
    for (int i = 0; i < count; ++i) source(next(), i);
    if (ins.op >= OPCODE_TEX && ins.op <= OPCODE_TXP) {
        p.ParseTextureUnit(next(), &ins.tex_unit);
        p.ParseTextureTarget(next(), &ins.tex_target);
    }
}
