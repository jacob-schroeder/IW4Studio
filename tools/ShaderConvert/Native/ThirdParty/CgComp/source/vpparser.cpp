#include "reader.h"

using namespace assembly;
using std::runtime_error;
using std::string;

CVPParser::CVPParser() {
    m_pInstructions = new Ins[1 + MAX_NV_VERTEX_PROGRAM_INSTRUCTIONS];
}

CVPParser::~CVPParser() = default;

int CVPParser::Parse(const char *str) {
    return Reader{*this, nullptr, nullptr, {}}.run(str);
}

const char *CVPParser::ParseOutputMask(const char *token, u8 *bits) {
    return mask(token, bits, false);
}

s32 CVPParser::ConvertInputReg(const char *token) {
    if (!strncasecmp(token,"TEXCOORD",8) && token[8] >= '0' && token[8] <= '7' && !token[9])
        return token[8] - '0' + 8;
    return semantic(token, {{"POSITION",0},{"WHGT",1},{"NORMAL",2},{"COLOR",3},
        {"COLOR0",3},{"DIFFUSE",3},{"COLOR1",4},{"SPECULAR",4},{"FOGCOORD",5}});
}

const char *CParser::Reader::relative(const char *s, Src &src) {
    if (!starts(s,"A0") && !starts(s,"A1")) return nullptr;
    src.reg = nvfx_reg(NVFXSR_IMM,0);
    src.indirect = true;
    src.indirect_reg = atoi(s+1) & 1;
    s += 2;
    if (*s == '.') {
        ++s;
        // The indirect selector occupies up to four characters, including punctuation.
        for (int n = 0; n < 4 && *s; ++n, ++s) {
            const char *channels = "xyzw";
            if (auto pos = strchr(channels, *s)) src.indirect_swz |= pos - channels;
        }
    }
    s = p.SkipSpaces(s);
    if (*s == '+' || *s == '-') {
        bool negative = *s == '-';
        s = p.SkipSpaces(s + 1);
        if (p.isDigit(*s)) {
            int offset;
            s = number(s, offset);
            if (offset < (negative ? 64 : 63)) src.reg.index = negative ? s32(0u - u32(offset)) : offset;
        }
    }
    return *s == ']' ? s + 1 : nullptr;
}

void CParser::Reader::vertex(const char *name, const char *suffix, int count) {
    if (p.m_nInstructions >= MAX_NV_VERTEX_PROGRAM_INSTRUCTIONS + (ins.op == OPCODE_END))
        throw runtime_error("Too many vertex instructions.");
    if (ins.op == OPCODE_END) {
        if (*suffix || (args && *args)) throw runtime_error("Unsupported vertex END suffix or operand.");
        return;
    }
    if (*suffix == 'C' && (p.m_nOption & (NV_OPTION_VP2 | NV_OPTION_VP3))) {
        ++suffix;
        ins.cc_update = 1;
        if ((p.m_nOption & NV_OPTION_VP3) && (*suffix == '0' || *suffix == '1'))
            ins.cc_update_reg = *suffix++ == '1';
    }
    if (*suffix) {
        if (strcasecmp(suffix, "_SAT")) throw runtime_error(string("Unsupported vertex opcode suffix: ") + name);
        ins.sat = 1;
    }

    auto dst = next();
    switch (ins.op) {
        case OPCODE_NOP:
            if (dst) throw runtime_error("Unexpected vertex NOP operand.");
            return;
        case OPCODE_BRA: case OPCODE_CAL: {
            if (!dst) throw runtime_error("Missing vertex branch destination.");
            auto length = strcspn(dst, "( \t\r\n");
            p.m_lJmpDst.push_back({string(dst, length), u32(p.m_nInstructions)});
            p.ParseMaskedDstRegExt(p.SkipSpaces(dst + length), &ins);
            return;
        }
    }
    destination(dst);
    switch (ins.op) {
        case OPCODE_COS: case OPCODE_SIN: case OPCODE_EX2: case OPCODE_EXP:
        case OPCODE_LG2: case OPCODE_LIT: case OPCODE_LOG: case OPCODE_RCC:
        case OPCODE_RCP: case OPCODE_RET: case OPCODE_RSQ:
            return source(next(), 2);
        case OPCODE_ADD: case OPCODE_SUB: case OPCODE_SWZ:
            source(next(), 0);
            return source(next(), 2);
        default:
            for (int i = 0; i < count; ++i) source(next(), i);
    }
}
