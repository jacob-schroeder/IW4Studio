#include "reader.h"
#include <algorithm>
#include <memory>

using namespace assembly;
using std::runtime_error;
using std::string;

char *assembly::take(char *&cursor, const char *delimiters) {
    if (!cursor) return nullptr;
    char *word = cursor + strspn(cursor, delimiters);
    cursor = strpbrk(word, delimiters);
    if (cursor) *cursor++ = 0;
    return *word ? word : nullptr;
}

char *cgcomp_strtok(char *text, const char *delimiters) {
    static thread_local char *tail;
    if (text) tail = text;
    return take(tail, delimiters);
}

const char *assembly::match(const char *s, s32 &index, std::initializer_list<Binding> bindings) {
    for (auto b : bindings) {
        if (starts(s, b.name)) {
            index = b.index;
            return s + strlen(b.name);
        }
    }
    return nullptr;
}

int assembly::semantic(const char *s, std::initializer_list<Binding> bindings) {
    for (auto b : bindings)
        if (!strcasecmp(s, b.name)) return b.index;
    return -1;
}

CParser::CParser() = default;
CParser::~CParser() {
    delete[] m_pInstructions;
    for (auto &p : m_lParameters) free(p.values);
}

bool CParser::isDigit(int c) { return unsigned(c) - '0' < 10; }
bool CParser::isLetter(int c) { return unsigned(c | 32) - 'a' < 26; }
bool CParser::isWhitespace(int c) { return c == 32 || c == 9 || c == 10 || c == 13; }

void CParser::InitInstruction(Ins *insn, u8 op) {
    auto empty = nvfx_src(nvfx_reg(NVFXSR_NONE, 0));
    *insn = nvfx_insn(false, op, -1, -1, empty.reg, 15, empty, empty, empty);
}

s32 CParser::GetParamType(const char *param_str) {
    static const char *const names[] = {
        "bool","bool1","bool2","bool3","bool4","float","float1","float2","float3","float4",
        "float3x4","float4x4","float3x3","float4x3",
        "sampler1D","sampler2D","sampler3D","samplerCUBE","samplerRECT"
    };
    for (int i = 0; i <= PARAM_SAMPLERRECT; ++i)
        if (!strcasecmp(param_str, names[i])) return i;
    return -1;
}

void CParser::InitParameter(param *p) {
    if (!p) return;
    int n = p->count, diagonal = 0;
    if (n <= 0 || n > 255)
        throw runtime_error("Shader parameter count does not fit the RSX constant record.");
    if (p->type >= PARAM_FLOAT3x4 && p->type <= PARAM_FLOAT4x3)
        diagonal = p->type == PARAM_FLOAT4x4 ? 4 : 3;
    if (diagonal > n) throw runtime_error("Matrix parameter has too few registers.");
    using Row = f32[4];
    p->values = static_cast<Row *>(calloc(size_t(n), sizeof(Row)));
    if (!p->values) throw std::bad_alloc();
    for (int k = 0; k < diagonal; ++k) p->values[k][k] = 1;
}

void CParser::ParseComment(const char *line) {
    if (!line || !*line) return;
    bool literal = !strncasecmp(++line, "const", 5);
    if (!literal && strncasecmp(line, "var", 3)) return;
    string copy(line + (literal ? 5 : 3));
    char *cursor = &copy[0];
    auto required = [&](const char *error) {
        auto s = take(cursor, " :");
        if (!s) throw runtime_error(error);
        return s;
    };
    param v;
    v.count = 1;
    auto checkLimit = [&] {
        if (m_lParameters.size() >= UINT16_MAX) throw runtime_error("Too many shader parameters.");
    };
    if (literal) {
        auto s = take(cursor, " ");
        if (!s) throw runtime_error("Incomplete constant declaration.");
        checkLimit();
        if (!starts(s, "c[")) return;
        v.index = atoi(s + 2);
        v.is_const = v.is_internal = 1;
        v.type = PARAM_FLOAT4;
    } else {
        v.type = u8(GetParamType(required("Incomplete parameter declaration.")));
        v.name = required("Missing parameter name.");
        while (auto s = take(cursor, " :")) {
            if (strstr(s, "$vin")) {
                auto reg = required("Missing input parameter binding.");
                v.index = !strncasecmp(reg, "ATTR", 4) ? atoi(reg + 4) : ConvertInputReg(reg);
            } else if (strstr(s, "texunit")) {
                v.index = atoi(required("Missing texture parameter binding."));
            } else if (*s == 'c') {
                v.is_const = 1;
                v.index = s[1] ? atoi(s + 2) : cursor ? atoi(cursor) : 0;
                auto count = take(cursor, " ,");
                if (count && isDigit(*count)) v.count = atoi(count);
            } else continue;
            break;
        }
        if (v.index < 0) return;
        checkLimit();
    }
    InitParameter(&v);
    std::unique_ptr<void, decltype(&free)> guard(v.values, free);
    if (literal)
        for (float &x : v.values[0])
            if (auto value = take(cursor, " =")) x = float(atof(value));
    m_lParameters.push_back(std::move(v));
    guard.release();
}

const char *CParser::ParseTempReg(const char *token, s32 *idx) {
    if (token && (*token == 'R' || *token == 'H') && isDigit(token[1]))
        return number(token + 1, *idx);
    throw runtime_error("Unsupported temporary register.");
}

void CParser::ParseTextureUnit(const char *token, s32 *texUnit) {
    *texUnit = -1;
    if (!token || !starts(token, "texture[") || !isDigit(token[8]))
        throw runtime_error("Unsupported texture unit.");
    int unit;
    auto end = number(token + 8, unit);
    if (*end != ']' || *SkipSpaces(end + 1)) throw runtime_error("Unsupported texture unit suffix.");
    *texUnit = unit;
}

void CParser::ParseTextureTarget(const char *token, s32 *texTarget) {
    *texTarget = -1;
    if (!token) throw runtime_error("Missing texture target.");
    string name(token);
    name.resize(name.find_last_not_of(' ') + 1);
    int id = PARAM_SAMPLER1D;
    for (auto kind : {"1D","2D","3D","CUBE","RECT","SHADOW1D","SHADOW2D","SHADOWRECT"}) {
        if (!strcasecmp(name.c_str(), kind)) {
            *texTarget = id;
            return;
        }
        ++id;
    }
    throw runtime_error("Unsupported texture target: " + name);
}

static const char *swizzle(const char *s, u8 *out, const char *error) {
    if (*s != '.') return s;
    const char *letters = "xyzw";
    auto n = std::min<size_t>(4, strspn(++s, letters));
    if (!n) throw runtime_error(error);
    for (size_t i = 0; i < 4; ++i)
        out[i] = u8(strchr(letters, s[std::min(i, n-1)]) - letters);
    return s + n;
}

const char *CParser::ParseRegSwizzle(const char *token, Src *reg) {
    if (!token || reg->reg.type <= 0) throw runtime_error("Unsupported source operand.");
    auto s = swizzle(token, reg->swz, "Empty source swizzle.");
    if (reg->abs && *s++ != '|') throw runtime_error("Unterminated absolute source operand.");
    s = SkipSpaces(s);
    if (*s) throw runtime_error(string("Unsupported source suffix: ") + s);
    return s;
}

const char *CParser::ConvertCond(const char *token, Ins *insn) {
    if (!token || !*token || !token[1]) throw runtime_error("Missing condition operand.");
    u8 code = 0;
    for (auto name : {"FL","LT","EQ","LE","GT","NE","GE","TR"}) {
        if (!strncasecmp(token, name, 2)) {
            insn->cc_cond = code;
            auto s = token + 2;
            if (isDigit(*s)) {
                if (*s > '1') throw runtime_error("Unsupported condition register.");
                insn->cc_test_reg = atoi(s++) & 1;
            }
            insn->cc_test = 1;
            return s;
        }
        ++code;
    }
    throw runtime_error(string("Unsupported condition operand: ") + token);
}

const char *CParser::ParseCond(const char *token, Ins *insn) {
    return swizzle(ConvertCond(token, insn), insn->cc_swz, "Empty condition swizzle.");
}

const char *CParser::ParseMaskedDstRegExt(const char *token, Ins *insn) {
    if (!token) throw runtime_error("Unsupported destination operand.");
    auto s = SkipSpaces(ParseOutputMask(token, &insn->mask));
    if (!insn->mask) throw runtime_error("Empty destination mask.");
    if (*s == '(') {
        s = ParseCond(s + 1, insn);
        if (*s != ')') throw runtime_error("Unterminated destination condition.");
        s = SkipSpaces(s + 1);
    }
    if (*s) throw runtime_error(string("Unsupported destination suffix: ") + s);
    return s;
}

static const char *subscript(const char *s, u32 base, s32 &index) {
    if (*s != '[' || s[1] < '0' || s[1] > '9') return nullptr;
    auto close = number(s + 1, index);
    index = s32(u32(index) + base);
    return *close == ']' ? close + 1 : nullptr;
}

static const char *tex(const char *s, int base, s32 &index) {
    if (!starts(s, "TEX") || s[3] < '0' || s[3] > '7') return nullptr;
    index = base + s[3] - '0';
    return s + 4;
}

const char *CParser::Reader::input(const char *s, s32 &index) {
    if (p.isDigit(*s)) return number(s, index);
    int color = outputs ? 1 : 3;
    if (starts(s, outputs ? "fragment." : "vertex.")) {
        s += outputs ? 9 : 7;
        if (starts(s, "texcoord")) return subscript(s + 8, outputs ? 4 : 8, index);
        if (!outputs && starts(s, "attrib")) return subscript(s + 6, 0, index);
        if (auto end = match(s, index, {{"position",0},{"color.secondary",color+1},
                {"color.primary",color},{"color",color},{"fogcoord",color+2}})) return end;
        return outputs ? match(s, index, {{"facing",14}})
                       : match(s, index, {{"weight",1},{"normal",2}});
    }
    if (auto end = tex(s, outputs ? 4 : 8, index)) return end;
    if (auto end = match(s, index, {{"COL0",color},{"COL1",color+1},{"FOGC",color+2}})) return end;
    return outputs ? match(s, index, {{"WPOS",0}})
                   : match(s, index, {{"OPOS",0},{"POSITION",0},{"WHGT",1},{"NRML",2}});
}

const char *CParser::Reader::result(const char *s, Reg &r, bool aliases) {
    r.type = NVFXSR_OUTPUT;
    if (aliases && outputs) {
        auto len = strcspn(s, ".( ");
        for (const auto &entry : *outputs) {
            if (entry.alias.size() == len && starts(s, entry.alias.c_str())) {
                r.index = entry.index;
                r.is_fp16 = entry.is_fp16;
                return s + len;
            }
        }
    }
    auto &id = r.index;
    if (p.isDigit(*s)) return number(s, id);
    if (outputs) {
        r.is_fp16 = starts(s, "COLH");
        auto end = match(s, id, {{"result.depth",1},{"DEPR",1},{"result.color",0},{"COLH",0},{"COLR",0}});
        if (end && !id && *end == '[' && p.isDigit(end[1])) return subscript(end, 1, id);
        return end;
    }
    if (starts(s, "result.")) {
        s += 7;
        if (starts(s, "texcoord")) return subscript(s + 8, 7, id);
        if (starts(s, "clip")) return subscript(s + 4, 17, id);
        return match(s, id, {{"position",0},{"pointsize",6},{"fogcoord",5},
            {"color.back.secondary",4},{"color.back.primary",3},{"color.back",3},
            {"color.front.secondary",2},{"color.front.primary",1},{"color.front",1},
            {"color.secondary",2},{"color.primary",1},{"color",1}});
    }
    if (auto end = tex(s, 7, id)) return end;
    return match(s, id, {{"HPOS",0},{"POSITION",0},{"COL0",1},{"COL1",2},{"BFC0",3},
        {"BFC1",4},{"FOGC",5},{"PSIZ",6},{"PSZ",6},{"TEMP",15}});
}

void CParser::Reader::destination(const char *s) {
    if (!s) throw runtime_error(outputs ? "Missing fragment destination operand."
                                        : "Missing vertex destination operand.");
    auto &r = ins.dst;
    if (starts(s,"RC") || starts(s,"HC") || (!outputs && starts(s,"CC"))) {
        if (outputs) r.index = 63;
        s += 2;
    } else if (*s == 'R' || *s == 'H') {
        r.type = NVFXSR_TEMP;
        r.is_fp16 = outputs && *s == 'H';
        s = p.ParseTempReg(s, &r.index);
    } else if (starts(s, "o[")) {
        s = result(s + 2, r, false);
        if (!s || *s != ']') throw runtime_error(outputs ? "Unsupported fragment output operand."
                                                         : "Unsupported vertex output operand.");
        ++s;
    } else if (outputs || starts(s,"re")) {
        s = result(s, r, true);
    } else if (starts(s,"A0") || starts(s,"A1")) {
        r.type = NVFXSR_ADDRESS;
        s = number(s + 1, r.index);
    } else throw runtime_error(string("Unsupported vertex destination: ") + s);
    p.ParseMaskedDstRegExt(s, &ins);
}

void CParser::Reader::source(const char *s, int slot) {
    if (!s) throw runtime_error(outputs ? "Missing fragment source operand." : "Missing vertex source operand.");
    Src &arg = ins.src[slot];
    arg.negate = *s == '-';
    if (arg.negate || *s == '+') ++s;
    if (*s == '|') {
        arg.abs = 1;
        ++s;
    }
    Reg &r = arg.reg;
    if (*s == 'R' || (outputs && *s == 'H')) {
        r.type = NVFXSR_TEMP;
        r.is_fp16 = *s == 'H';
        s = p.ParseTempReg(s, &r.index);
    } else if (*s == (outputs ? 'f' : 'v')) {
        r = nvfx_reg(NVFXSR_INPUT,-1);
        if (s[1] == '[') {
            s = input(s + 2, r.index);
            if (!s || *s != ']') throw runtime_error(outputs ? "Unsupported fragment input operand."
                                                             : "Unsupported vertex input operand.");
            ++s;
        } else if (outputs || s[1] == 'e') s = input(s, r.index);
    } else if (starts(s, "c[")) {
        if (p.isDigit(s[2])) {
            r.type = NVFXSR_CONST;
            s = subscript(s + 1, 0, r.index);
            if (outputs) {
                if (!s) throw runtime_error("Unterminated fragment constant operand.");
                for (const auto &v : p.m_lParameters) {
                    if (v.is_const && u32(r.index) - u32(v.index) < u32(v.count)) {
                        if (v.is_internal) r.type = NVFXSR_IMM;
                        break;
                    }
                }
            }
        } else if (!outputs) s = relative(s + 2, arg);
    } else if (!outputs && starts(s,"texture[")) {
        p.ParseTextureUnit(s, &ins.tex_unit);
        p.ParseTextureTarget(next(), &ins.tex_target);
        r = nvfx_reg(NVFXSR_SAMPLER, ins.tex_unit);
        return;
    }
    p.ParseRegSwizzle(s, &arg);
}

namespace {
struct Mnemonic {
    const char *name;
    u8 code;
    s8 vertex, fragment; // Source counts, or -1 if unavailable in that stage.
};

const Mnemonic operations[] = {
    {"MOV",OPCODE_MOV,1,1}, {"ADD",OPCODE_ADD,2,2}, {"MUL",OPCODE_MUL,2,2},
    {"MAD",OPCODE_MAD,3,3}, {"DP3",OPCODE_DP3,2,2}, {"DP4",OPCODE_DP4,2,2},
    {"ABS",OPCODE_ABS,1,1}, {"SUB",OPCODE_SUB,2,2}, {"MIN",OPCODE_MIN,2,2},
    {"MAX",OPCODE_MAX,2,2}, {"FLR",OPCODE_FLR,1,1}, {"FRC",OPCODE_FRC,1,1},
    {"DPH",OPCODE_DPH,2,2}, {"DST",OPCODE_DST,2,2}, {"LRP",OPCODE_LRP,3,3},
    {"COS",OPCODE_COS,1,1}, {"SIN",OPCODE_SIN,1,1}, {"EX2",OPCODE_EX2,1,1},
    {"LG2",OPCODE_LG2,1,1}, {"LIT",OPCODE_LIT,1,1}, {"POW",OPCODE_POW,2,2},
    {"RCP",OPCODE_RCP,1,1}, {"RSQ",OPCODE_RSQ,1,1}, {"SEQ",OPCODE_SEQ,2,2},
    {"SFL",OPCODE_SFL,2,2}, {"SGE",OPCODE_SGE,2,2}, {"SGT",OPCODE_SGT,2,2},
    {"SLE",OPCODE_SLE,2,2}, {"SLT",OPCODE_SLT,2,2}, {"SNE",OPCODE_SNE,2,2},
    {"STR",OPCODE_STR,2,2}, {"SWZ",OPCODE_SWZ,2,1}, {"TEX",OPCODE_TEX,2,1},
    {"TXB",OPCODE_TXB,2,1}, {"TXL",OPCODE_TXL,2,1}, {"TXP",OPCODE_TXP,2,1},
    {"CAL",OPCODE_CAL,0,0}, {"RET",OPCODE_RET,1,0}, {"XPD",OPCODE_XPD,2,2},
    {"ARL",OPCODE_ARL,1,-1}, {"ARR",OPCODE_ARR,1,-1}, {"ARA",OPCODE_ARA,1,-1},
    {"NOP",OPCODE_NOP,0,-1}, {"EXP",OPCODE_EXP,1,-1}, {"LOG",OPCODE_LOG,1,-1},
    {"BRA",OPCODE_BRA,0,-1}, {"RCC",OPCODE_RCC,1,-1}, {"SSG",OPCODE_SSG,2,-1},
    {"PUSHA",OPCODE_PUSHA,0,-1}, {"POPA",OPCODE_POPA,0,-1},
    {"CMP",OPCODE_CMP,-1,3}, {"DDX",OPCODE_DDX,-1,1}, {"DDY",OPCODE_DDY,-1,1},
    {"DIV",OPCODE_DIV,-1,2}, {"DP2A",OPCODE_DP2A,-1,3}, {"DP2",OPCODE_DP2,-1,2},
    {"KIL",OPCODE_KIL,-1,0}, {"NRM",OPCODE_NRM3,-1,1}, {"RFL",OPCODE_RFL,-1,2},
    {"SCS",OPCODE_SCS,-1,1}, {"TXD",OPCODE_TXD,-1,3}, {"X2D",OPCODE_X2D,-1,3},
    {"PK2H",OPCODE_PK2H,-1,1}, {"PK2US",OPCODE_PK2US,-1,1},
    {"PK4B",OPCODE_PK4B,-1,1}, {"PK4UB",OPCODE_PK4UB,-1,1},
    {"UP2H",OPCODE_UP2H,-1,1}, {"UP2US",OPCODE_UP2US,-1,1},
    {"UP4B",OPCODE_UP4B,-1,1}, {"UP4UB",OPCODE_UP4UB,-1,1},
    {"BRK",OPCODE_BRK,-1,0}, {"IF",OPCODE_IF,-1,0}, {"ELSE",OPCODE_ELSE,-1,0},
    {"LOOP",OPCODE_BGNLOOP,-1,1}, {"REP",OPCODE_BGNREP,-1,1},
    {"ENDIF",OPCODE_ENDIF,-1,0}, {"ENDREP",OPCODE_ENDREP,-1,0},
    {"ENDLOOP",OPCODE_ENDLOOP,-1,0}, {"END",OPCODE_END,0,0}
};
}

void CParser::Reader::line(char *s) {
    if (!outputs) {
        s += strspn(s, " ");
        if (*s == '#') return;
    }
    if (auto colon = strchr(s, ':')) {
        bool valid = !p.isDigit(*s);
        for (auto c = s; valid && c != colon; ++c)
            valid = p.isDigit(*c) || p.isLetter(*c) || *c == '_';
        if (valid) {
            auto label = take(s, ": ");
            if (label && !outputs) p.m_lIdent.push_back({label, u32(p.m_nInstructions)});
            s = colon + 1;
        }
    }
    s += strspn(s," ");
    if (!*s || (outputs && *s == '#')) return;
    if (outputs && (starts(s, "OUTPUT ") || starts(s, "SHORT OUTPUT "))) {
        declareOutput(s + (*s == 'S' ? 13 : 7), *s == 'S');
        return;
    }
    auto name = take(s, " ");
    args = s ? s + strspn(s, " ") : nullptr;
    auto directive = [&](const char *keyword) {
        return outputs ? s && !strcmp(name, keyword) : !strcasecmp(name, keyword);
    };
    if (directive("OPTION")) {
        auto option = outputs ? "NV_fragment_program2" : "NV_vertex_program3";
        auto n = strlen(option);
        if (!args || strncasecmp(args, option, n) || *p.SkipSpaces(args + n)) {
            if (outputs) throw runtime_error(string("Unsupported fragment option: ") + args);
            throw runtime_error("Unsupported vertex option.");
        }
        p.m_nOption |= outputs ? int(NV_OPTION_FP2) : int(NV_OPTION_VP3);
        return;
    }
    bool address = !outputs && directive("ADDRESS");
    if (address || directive("TEMP")) {
        if (outputs) args = s;
        auto part = next();
        if (!part) {
            if (address) throw runtime_error("Missing vertex address declaration.");
            throw runtime_error(outputs ? "Missing fragment temporary declaration."
                                        : "Missing vertex temporary declaration.");
        }
        do {
            s32 index;
            if (address) {
                if (!(starts(part,"A0") || starts(part,"A1")) || *p.SkipSpaces(part+2))
                    throw runtime_error("Unsupported vertex address declaration.");
            } else if ((!outputs && *part != 'R') || *p.SkipSpaces(p.ParseTempReg(part,&index)))
                throw runtime_error(outputs ? "Unsupported fragment temporary declaration."
                                            : "Unsupported vertex temporary declaration.");
        } while ((part = next()));
        return;
    }

    for (const auto &op : operations) {
        int count = outputs ? op.fragment : op.vertex;
        if (count < 0 || !starts(name, op.name)) continue;
        auto suffix = name + strlen(op.name);
        p.InitInstruction(&ins, op.code);
        if (outputs) fragment(name, suffix, count);
        else vertex(name, suffix, count);
        if (next()) throw runtime_error(outputs ? "Too many fragment operands." : "Too many vertex operands.");
        p.m_pInstructions[p.m_nInstructions++] = ins;
        return;
    }
    throw runtime_error(string(outputs ? "Unsupported fragment opcode or declaration: "
                                       : "Unsupported vertex opcode or declaration: ") + name);
}

int CParser::Reader::run(const char *text) {
    bool active = false;
    while (*text) {
        auto length = strcspn(text, "\n");
        if (length > 254) throw runtime_error(outputs ? "Fragment assembly line exceeds parser capacity."
                                                      : "Vertex assembly line exceeds parser capacity.");
        char buffer[256];
        memcpy(buffer, text, length);
        text += length;
        if (*text) ++text;
        buffer[length] = 0;
        auto end = buffer + strcspn(buffer, ";\r");
        *end = 0;
        std::replace(buffer, end, '\t', ' ');
        if (*buffer == '#') p.ParseComment(buffer);
        else if (!active)
            active = starts(buffer, outputs ? "!!FP2.0" : "!!VP2.0") ||
                     starts(buffer, outputs ? "!!ARBfp1.0" : "!!ARBvp1.0");
        else {
            auto before = p.m_nInstructions;
            line(buffer);
            if (before != p.m_nInstructions && ins.op == OPCODE_END) break;
        }
    }
    if (!p.m_nInstructions || p.m_pInstructions[p.m_nInstructions-1].op != OPCODE_END)
        throw runtime_error(outputs ? "Fragment assembly is missing END." : "Vertex assembly is missing END.");
    for (auto &ref : p.m_lJmpDst) {
        auto &labels = p.m_lIdent;
        auto target = std::find_if(labels.begin(), labels.end(), [&](const jmpdst &l) { return l.ident == ref.ident; });
        if (target == labels.end()) throw runtime_error("Vertex identifier not found: " + ref.ident);
        p.m_pInstructions[ref.location].dst = nvfx_reg(NVFXSR_RELOCATED, s32(target->location));
    }
    return 0;
}
