#include <algorithm>
#include <cfloat>
#include <cstring>
#include <stdexcept>
#include "compilerfp.h"

namespace {
using Ins = struct nvfx_insn;
using Reg = struct nvfx_reg;
using Arg = struct nvfx_src;
using std::runtime_error;

u64 bit(int n) { return 1ULL << n; }
int slot(Reg r) { return r.is_fp16 ? r.index / 2 : r.index; }

int freeSlot(u64 used, const char *error)
{
    for (int i = 0; i != NUM_HW_REGS; ++i)
        if (!(used & bit(i))) return i;
    throw runtime_error(error);
}

template<typename F>
void eachRegister(Ins *code, int n, F visit)
{
    for (int k = 0; k < n; ++k) {
        Ins &i = code[k];
        visit(i.dst, true);
        for (Arg &a : i.src) visit(a.reg, false);
    }
}

void checkKills(const Ins *code, int n)
{
    bool scratch = false, flow = false;
    for (int k = 0; k < n; ++k) {
        const Ins &i = code[k];
        if (scratch && i.cc_test && i.cc_cond != NVFX_COND_FL && i.cc_cond != NVFX_COND_TR)
            throw runtime_error("Vector KIL would overwrite condition state used later.");
        switch (i.op) {
        case OPCODE_KIL: scratch = true; break;
        case OPCODE_BGNLOOP: case OPCODE_ENDLOOP: case OPCODE_BGNREP: case OPCODE_ENDREP:
        case OPCODE_BGNSUB: case OPCODE_ENDSUB: case OPCODE_CAL: case OPCODE_RET:
        case OPCODE_IF: case OPCODE_ELSE: case OPCODE_ENDIF:
        case OPCODE_BRA: case OPCODE_BRK: case OPCODE_CONT:
            flow = true;
        }
    }
    if (scratch && flow)
        throw runtime_error("Vector KIL lowering requires straight-line fragment assembly.");
}

void validate(Reg r)
{
    if (u32(r.index) >= NUM_HW_REGS)
        throw runtime_error("Fragment temporary or output register is out of range.");
}

u32 lanes(const u8 *v) { return v[0] | v[1] << 2 | v[2] << 4 | v[3] << 6; }
u32 condition(const Ins &i) { return (lanes(i.cc_swz) << 21) | (i.cc_cond << 18); }

void checkSources(const Ins &i)
{
    const Reg *input = nullptr, *constant = nullptr;
    for (const Arg &a : i.src) {
        const Reg &r = a.reg;
        if (r.type == NVFXSR_INPUT) {
            if (input && input->index != r.index)
                throw runtime_error("Fragment instruction uses distinct input registers.");
            input = &r;
        }
        if (r.type == NVFXSR_CONST || r.type == NVFXSR_IMM) {
            if (constant && (constant->index != r.index || constant->type != r.type))
                throw runtime_error("Fragment instruction uses distinct constant registers.");
            constant = &r;
        }
    }
}

Arg emptyArg() { return nvfx_src(nvfx_reg(NVFXSR_NONE, 0)); }
Arg splat(Arg v, int channel) { return nvfx_src_swz(v, channel, channel, channel, channel); }

Ins basic(Reg d, u8 mask, Arg a, Arg b = emptyArg(), Arg c = emptyArg(), bool saturate = false)
{
    return nvfx_insn(saturate, 0, -1, -1, d, mask, a, b, c);
}

enum Hardware {
    Move = 1, Multiply, Add, Mad, Dot3, Dot4, Distance, Minimum, Maximum, Less,
    GreaterEqual, LessEqual, Greater, Different, Equal, Fraction, Floor, Kill, PackBytes,
    UnpackBytes, Dx, Dy, Sample, Project, Reciprocal = 26, InverseRoot, Exp2, Log2,
    Zero = 33, Cosine, Sine, PackHalf, UnpackHalf, PackUBytes = 39, UnpackUBytes,
    PackUShort, UnpackUShort, Lod = 47, Bias = 49, Dot2 = 56, Normalize, LitExp = 60
};
}

struct CCompilerFP::Emitter {
    CCompilerFP &out;
    std::list<param> params;
    u64 scratchR = 0, scratchH = 0;
    f32 light[1][4] = {{0, FLT_MIN, 0, 0}};

    Emitter(CCompilerFP &output, CParser &parser) : out(output), params(parser.GetParameters()) {}

    void arrange(Ins *code, int count)
    {
        u64 outputs = 0, temps = 0, used = 0;
        eachRegister(code, count, [&](Reg &r, bool) {
            if (r.type != NVFXSR_TEMP && r.type != NVFXSR_OUTPUT) return;
            validate(r);
            u64 place = bit(slot(r));
            used |= place;
            if (r.type == NVFXSR_OUTPUT) outputs |= place;
            else if (!r.is_fp16) temps |= place;
        });

        int map[NUM_HW_REGS];
        for (int k = 0; k < NUM_HW_REGS; ++k) {
            map[k] = k;
            if (outputs & temps & bit(k)) {
                map[k] = freeSlot(used, "No fragment temporary register left to separate an output.");
                used |= bit(map[k]);
                out.highWater = std::max(out.highWater, map[k] + 1);
            }
        }

        // Each of the lower 24 R registers aliases a pair of H registers.
        u64 pairs = 0, singles = 0;
        eachRegister(code, count, [&](Reg &r, bool destination) {
            if (r.type == NVFXSR_TEMP) {
                if (!r.is_fp16) r.index = map[r.index];
            } else if (!destination || r.type != NVFXSR_OUTPUT) return;
            out.occupied |= bit(slot(r));
            if (r.is_fp16) singles |= bit(r.index);
            else if (r.index < NUM_HW_REGS / 2) pairs |= 3ULL << (2 * r.index);
        });

        out.halves |= pairs | singles;
        if (!(pairs & singles)) return;
        for (int k = 0; k < NUM_HW_REGS; ++k)
            map[k] = (singles & ~pairs & bit(k)) ? k : -1;
        int cursor = 0, replacement = 0;
        for (int scan = 0; scan < NUM_HW_REGS && cursor < NUM_HW_REGS; ++scan) {
            if (map[cursor] < 0) {
                if (!((pairs | singles) & bit(scan)) && map[scan] < 0)
                    map[cursor++] = replacement;
                ++replacement;
            }
            if (cursor < NUM_HW_REGS && map[cursor] >= 0) ++cursor;
        }
        eachRegister(code, count, [&](Reg &r, bool) {
            if (r.type != NVFXSR_TEMP || !r.is_fp16) return;
            r.index = map[r.index];
            validate(r);
            out.halves |= bit(r.index);
            out.occupied |= bit(slot(r));
        });
    }

    Arg temporary(const Ins &i)
    {
        bool half = i.dst.type == NVFXSR_TEMP && i.dst.is_fp16;
        for (const Arg &arg : i.src)
            if (arg.reg.type == NVFXSR_TEMP && !arg.reg.is_fp16) half = false;
        int id = freeSlot(half ? out.halves : out.occupied,
                          "No fragment temporary register left to allocate.");
        u64 r = bit(half ? id / 2 : id);
        u64 h = half ? bit(id) : id < NUM_HW_REGS / 2 ? 3ULL << (2 * id) : 0;
        scratchR |= r;
        scratchH |= h;
        out.occupied |= r;
        out.halves |= h;
        return nvfx_src(nvfx_reg(NVFXSR_TEMP, id));
    }

    const param *lookup(int index, bool literal) const
    {
        for (const param &p : params)
            if (bool(p.is_const) == literal && bool(p.is_internal) == literal &&
                p.count > 0 && u32(index) - u32(p.index) < u32(p.count)) return &p;
        return nullptr;
    }

    const f32 *immediate(Reg r) const
    {
        auto *p = r.type == NVFXSR_IMM ? lookup(r.index, true) : nullptr;
        return p && p->values ? p->values[0] : nullptr;
    }

    u32 append()
    {
        u32 address = u32(out.program.size());
        if (address >= 8 * MAX_NV_FRAGMENT_PROGRAM_INSTRUCTIONS)
            throw runtime_error("Fragment program exceeds the supported instruction limit.");
        out.program.push_back({});
        return address;
    }

    void input(int index, u32 *words, bool disablePC)
    {
        if (u32(index) >= MAX_NV_FRAGMENT_PROGRAM_INPUTS && index != 14)
            throw runtime_error("Fragment input register is out of range.");
        words[0] |= index << 13;
        if (index < 4) {
            static const u32 mask[] = {0, 5, 10, 16};
            out.inputs |= mask[index];
        } else if (index < 12) {
            int coord = 1 << (index - 4);
            out.inputs |= coord << 14;
            out.coordinates |= coord;
            words[3] |= (u32(disablePC) << 31) | (0x7fcu << 19);
            const param *p = lookup(index, false);
            if (p && p->index != -1)
                (p->type > PARAM_FLOAT2 ? out.spatial : out.planar) |= coord;
        }
    }

    void argument(const Ins &i, int pos, u32 *words)
    {
        const Arg &a = i.src[pos];
        Reg r = a.reg;
        u32 bits = (lanes(a.swz) << 9) | (a.negate << 17);
        if (a.abs) bits |= 1u << (pos ? 18 : 29);
        if (r.is_fp16) bits |= 256;
        switch (r.type) {
        case NVFXSR_NONE: break;
        case NVFXSR_TEMP: bits |= u32(r.index) << 2; break;
        case NVFXSR_INPUT:
            input(r.index, words, i.disable_pc);
            bits |= 1;
            break;
        case NVFXSR_CONST:
        case NVFXSR_IMM: {
            u32 place = out.last + 1;
            if (out.program.size() == place) append();
            if (r.type == NVFXSR_CONST)
                out.patches.push_back({place, r.index, -1});
            else {
                const f32 *value = immediate(r);
                if (!value) throw runtime_error("Fragment immediate constant has no value.");
                std::memcpy(out.program[place].data, value, 4 * sizeof(f32));
            }
            bits |= 2;
            break;
        }
        case NVFXSR_OUTPUT: throw runtime_error("Output register used as fragment input.");
        default: throw runtime_error("Unsupported fragment source register type.");
        }
        words[1 + pos] |= bits;
    }

    void write(Hardware op, const Ins &i, unsigned unit = 0)
    {
        checkSources(i);
        out.last = append();
        Reg d = i.dst;
        u32 target = (u32(d.index) << 1) | (d.is_fp16 ? 128u : 0u);
        if (op == Kill) out.flags |= NV30_3D_FP_CONTROL_USES_KIL;
        switch (d.type) {
        case NVFXSR_TEMP:
            out.highWater = std::max(out.highWater, slot(d) + 1);
            break;
        case NVFXSR_NONE: target |= 1u << 30; break;
        case NVFXSR_OUTPUT:
            if (!d.index && !d.is_fp16) out.flags |= 64;
            if (d.index == 1) out.flags |= 14;
            break;
        default: throw runtime_error("Unsupported fragment destination register type.");
        }
        fragment_program_exec instr{{
            target | u32(i.cc_update) << 8 | u32(i.mask) << 9 | unit << 17 |
            u32(i.precision) << 22 | u32(op) << 24 | u32(i.sat) << 31,
            condition(i), u32(i.scale) << 28, 0
        }};
        for (int pos = 0; pos < 3; ++pos) argument(i, pos, instr.data);
        out.program[out.last] = instr;
    }

    void open(const Ins &i)
    {
        out.last = append();
        auto *w = out.program[out.last].data;
        w[1] = condition(i);
        if (i.op == OPCODE_BRK) {
            w[0] = 1u << 30;
            w[2] = 1u << 31;
        } else if (i.op == OPCODE_IF) {
            w[0] = 0x42400000;
            out.choices.push_back(out.last);
        } else {
            bool repeat = i.op == OPCODE_BGNREP;
            auto *v = immediate(i.src[0].reg);
            if (!v || v[0] < 0 || v[0] > 255)
                throw runtime_error(repeat ? "Input to REP must be immediate number 0-255."
                                           : "Input to LOOP must be immediate number 0-255.");
            w[0] = repeat ? 0x44400000 : 0x43400000;
            u32 n = u32(int(v[0])), start = repeat ? n : u32(int(v[1]));
            u32 step = repeat ? n : u32(int(v[2]));
            w[2] = 0x80000000 | n << 2 | start << 10 | step << 19;
            (repeat ? out.repeats : out.loops).push_back(out.last);
        }
    }

    void patch(std::vector<u32> &stack, int op)
    {
        if (stack.empty()) throw runtime_error("Unknown RSX assembler failure.");
        u32 *w = out.program[stack.back()].data;
        u32 target = u32(out.program.size()) * 4;
        if (op == OPCODE_ELSE || (op == OPCODE_ENDIF && !w[2])) w[2] = target | 0x80000000;
        if (op != OPCODE_ELSE) {
            w[3] = target;
            stack.pop_back();
        }
    }

    void lower(Ins i)
    {
        const Arg a = i.src[0], b = i.src[1], c = i.src[2], none = emptyArg();
        auto finish = [&](Hardware op, Arg value) {
            i.src[0] = value;
            i.src[1] = i.src[2] = none;
            write(op, i);
        };
        switch (i.op) {
        case OPCODE_END:
            if (out.program.empty()) out.last = append();
            out.program[out.last].data[0] |= 1;
            return;
        case OPCODE_BRK: case OPCODE_BGNLOOP: case OPCODE_BGNREP: case OPCODE_IF:
            return open(i);
        case OPCODE_ENDLOOP: return patch(out.loops, i.op);
        case OPCODE_ENDREP: return patch(out.repeats, i.op);
        case OPCODE_ELSE: case OPCODE_ENDIF: return patch(out.choices, i.op);
        case OPCODE_KIL: {
            Ins predicate = i;
            predicate.cc_update = 1;
            write(Move, predicate);
            i.src[0] = none;
            i.cc_test = 1;
            i.cc_cond = NVFX_COND_LT;
            return write(Kill, i);
        }
        case OPCODE_KIL_NV: return write(Kill, i);
        case OPCODE_TEX: case OPCODE_TXB: case OPCODE_TXP: case OPCODE_TXL: {
            if (u32(i.tex_unit) >= 16) return;
            Hardware op = Sample;
            if (i.op == OPCODE_TXP) op = Project;
            if (i.op == OPCODE_TXB) op = Bias;
            if (i.op == OPCODE_TXL) {
                op = Lod;
                i.src[1] = splat(a, 3);
                i.src[2] = none;
            }
            return write(op, i, i.tex_unit);
        }
        case OPCODE_DDX: case OPCODE_DDY: {
            Hardware op = i.op == OPCODE_DDX ? Dx : Dy;
            if (!(i.mask & 12)) return write(op, i);
            Arg t = temporary(i);
            write(op, basic(t.reg, 3, nvfx_src_swz(a, 2,3,2,3), none, none, i.sat));
            write(Move, basic(t.reg, 12, nvfx_src_swz(t, 0,1,0,1)));
            write(op, basic(t.reg, 3, a, none, none, i.sat));
            return write(Move, basic(i.dst, i.mask, t));
        }
        case OPCODE_ABS: return finish(Move, nvfx_src_abs(a));
        case OPCODE_SUB:
            i.src[1] = nvfx_src_neg(b);
            i.src[2] = none;
            return write(Add, i);
        case OPCODE_LRP: {
            Arg t = temporary(i);
            write(Mad, basic(t.reg, i.mask, nvfx_src_neg(a), c, c));
            return write(Mad, basic(i.dst, i.mask, a, b, t, i.sat));
        }
        case OPCODE_CMP: {
            Arg flag = temporary(i), t = temporary(i);
            auto stage = [&](Hardware op, Reg d, Arg x, Arg y, Arg z) {
                Ins part = basic(d, i.mask, x, y, z);
                part.disable_pc = i.disable_pc;
                part.precision = i.precision;
                write(op, part);
            };
            stage(Zero, flag.reg, none, none, none);
            stage(Less, flag.reg, a, flag, none);
            stage(Mad, t.reg, nvfx_src_neg(flag), c, c);
            stage(Mad, t.reg, flag, b, t);
            return finish(Move, t);
        }
        case OPCODE_POW: {
            Arg x = splat(temporary(i), 0);
            write(Log2, basic(x.reg, 1, a));
            write(Multiply, basic(x.reg, 1, x, b));
            return finish(Exp2, x);
        }
        case OPCODE_LIT: {
            Arg t = temporary(i);
            // LIT addresses the parameter ordinal but the implicit value retains register -1.
            Arg limit = nvfx_src(nvfx_reg(NVFXSR_IMM, s32(params.size())));
            params.emplace_back();
            param &p = params.back();
            p.is_const = p.is_internal = p.count = 1;
            p.type = PARAM_FLOAT4;
            p.values = light;
            write(Maximum, basic(t.reg, 10, nvfx_src_swz(a, 0,0,0,1), nvfx_src_swz(limit, 0,0,1,1)));
            write(Log2, basic(t.reg, 8, splat(t, 3)));
            write(Multiply, basic(t.reg, 8, splat(t, 3), splat(a, 3)));
            return finish(LitExp, nvfx_src_swz(t, 1,1,3,3));
        }
        case OPCODE_MOV: return write(Move, i);
        case OPCODE_MUL: return write(Multiply, i);
        case OPCODE_ADD: return write(Add, i);
        case OPCODE_MAD: return write(Mad, i);
        case OPCODE_DP2: return write(Dot2, i);
        case OPCODE_DP3: return write(Dot3, i);
        case OPCODE_DP4: return write(Dot4, i);
        case OPCODE_DST: return write(Distance, i);
        case OPCODE_MIN: return write(Minimum, i);
        case OPCODE_MAX: return write(Maximum, i);
        case OPCODE_NRM3: return write(Normalize, i);
        case OPCODE_SLT: return write(Less, i);
        case OPCODE_SGE: return write(GreaterEqual, i);
        case OPCODE_SLE: return write(LessEqual, i);
        case OPCODE_SGT: return write(Greater, i);
        case OPCODE_SNE: return write(Different, i);
        case OPCODE_SEQ: return write(Equal, i);
        case OPCODE_SFL: return write(Zero, i);
        case OPCODE_FRC: return write(Fraction, i);
        case OPCODE_FLR: return write(Floor, i);
        case OPCODE_RCP: return write(Reciprocal, i);
        case OPCODE_RSQ: return write(InverseRoot, i);
        case OPCODE_EX2: return write(Exp2, i);
        case OPCODE_LG2: return write(Log2, i);
        case OPCODE_COS: return write(Cosine, i);
        case OPCODE_SIN: return write(Sine, i);
        case OPCODE_PK2H: return write(PackHalf, i);
        case OPCODE_UP2H: return write(UnpackHalf, i);
        case OPCODE_PK4B: return write(PackBytes, i);
        case OPCODE_UP4B: return write(UnpackBytes, i);
        case OPCODE_PK4UB: return write(PackUBytes, i);
        case OPCODE_UP4UB: return write(UnpackUBytes, i);
        case OPCODE_PK2US: return write(PackUShort, i);
        case OPCODE_UP2US: return write(UnpackUShort, i);
        default: throw runtime_error("Unsupported fragment opcode: " + std::to_string(i.op));
        }
    }
};

void CCompilerFP::Compile(CParser *pParser)
{
    Ins *code = pParser->GetInstructions();
    int count = pParser->GetInstructionCount();
    checkKills(code, count);
    Emitter emit(*this, *pParser);
    emit.arrange(code, count);
    for (int k = 0; k < count; ++k) {
        emit.lower(code[k]);
        occupied &= ~emit.scratchR;
        halves &= ~emit.scratchH;
        emit.scratchR = emit.scratchH = 0;
    }
}
