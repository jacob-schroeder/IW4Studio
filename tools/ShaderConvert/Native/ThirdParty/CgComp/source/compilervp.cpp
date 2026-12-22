#include "compilervp.h"
#include <stdexcept>
#include <string>

namespace {
using Inst = struct nvfx_insn;
using Src = struct nvfx_src;
using Reg = struct nvfx_reg;
using std::runtime_error;

constexpr u32 vectorOp(u32 id) { return id << NV40_VP_INST_VEC_OPCODE_SHIFT; }
constexpr u32 scalarOp(u32 id) { return id << NV40_VP_INST_SCA_OPCODE_SHIFT; }
constexpr u32 moveOp = vectorOp(1), madOp = vectorOp(4);
const char *const exhausted = "No vertex temporary register left to allocate.";

u32 nativeOp(u8 op) {
    switch (op) {
        case OPCODE_MOV: return moveOp;
        case OPCODE_MUL: return vectorOp(2);
        case OPCODE_ADD: return vectorOp(3);
        case OPCODE_MAD: return madOp;
        case OPCODE_DP3: return vectorOp(5);
        case OPCODE_DPH: return vectorOp(6);
        case OPCODE_DP4: return vectorOp(7);
        case OPCODE_DST: return vectorOp(8);
        case OPCODE_MIN: return vectorOp(9);
        case OPCODE_MAX: return vectorOp(10);
        case OPCODE_SLT: return vectorOp(11);
        case OPCODE_SGE: return vectorOp(12);
        case OPCODE_ARL: return vectorOp(13);
        case OPCODE_FRC: return vectorOp(14);
        case OPCODE_FLR: return vectorOp(15);
        case OPCODE_SEQ: return vectorOp(16);
        case OPCODE_SFL: return vectorOp(17);
        case OPCODE_SGT: return vectorOp(18);
        case OPCODE_SLE: return vectorOp(19);
        case OPCODE_SNE: return vectorOp(20);
        case OPCODE_STR: return vectorOp(21);
        case OPCODE_SSG: return vectorOp(22);
        case OPCODE_RCP: return scalarOp(2);
        case OPCODE_RCC: return scalarOp(3);
        case OPCODE_RSQ: return scalarOp(4);
        case OPCODE_EXP: return scalarOp(5);
        case OPCODE_LOG: return scalarOp(6);
        case OPCODE_LIT: return scalarOp(7);
        case OPCODE_LG2: return scalarOp(13);
        case OPCODE_EX2: return scalarOp(14);
        case OPCODE_SIN: return scalarOp(15);
        case OPCODE_COS: return scalarOp(16);
        default: throw runtime_error("Unknown vertex instruction: " + std::to_string(op));
    }
}

u32 selectors(const u8 *v) {
    return (v[0] << 6) | (v[1] << 4) | (v[2] << 2) | v[3];
}

void validateTemp(u32 index) {
    if (index >= 32) throw runtime_error("Vertex temporary register is out of range.");
}

int textureWidth(const std::list<param>& params, s32 index) {
    for (const auto& p : params) {
        if (p.is_const || p.is_internal || index < p.index || s64(index) - p.index >= p.count)
            continue;
        if (p.type == PARAM_FLOAT) return 1;
        if (p.type == PARAM_FLOAT2) return 2;
        if (p.type == PARAM_FLOAT3) return 3;
        break;
    }
    return 0;
}
}

void CCompilerVP::Compile(CParser *pParser) {
    const int count = pParser->GetInstructionCount();
    Inst *source = pParser->GetInstructions();
    auto params = pParser->GetParameters();
    int highest = -1;
    auto consider = [&](Reg r) {
        if (r.type == NVFXSR_TEMP && r.index > highest) highest = r.index;
    };
    for (int i = 0; i < count; ++i) {
        consider(source[i].dst);
        for (const auto& s : source[i].src) consider(s.reg);
    }
    if (highest >= 32 - reserved) throw runtime_error(exhausted);
    reserved += highest + 1;

    // Each expansion uses at most one extra register, above the full source range.
    auto scratch = [&]() {
        if (reserved == 32) throw runtime_error(exhausted);
        return nvfx_src(nvfx_reg(NVFXSR_TEMP, reserved));
    };
    const Src blank = nvfx_src(nvfx_reg(NVFXSR_NONE, 0));
    auto plain = [&](u32 op, Reg dst, u8 mask, Src a, Src b, Src c, bool saturate) {
        auto step = nvfx_insn(saturate, 0, -1, -1, dst, mask, a, b, c);
        encode(step, op);
    };

    std::vector<u32> position(count);
    std::list<nvfx_relocation> pending;
    for (int i = 0; i < count; ++i) {
        Inst& current = source[i];
        position[i] = u32(program.size());
        const auto& a = current.src[0];
        const auto& b = current.src[1];
        const auto& c = current.src[2];
        auto finish = [&](u32 op, Src x, Src y, Src z) {
            Inst last = nvfx_insn_ctor(&current, current.dst, x, y, z);
            encode(last, op);
        };
        switch (current.op) {
            case OPCODE_END:
            case OPCODE_NOP:
                if (program.empty() || current.op == OPCODE_NOP)
                    plain(0, blank.reg, 0, blank, blank, blank, false);
                if (current.op == OPCODE_END) program.back().data[3] |= 1;
                break;
            case OPCODE_BRA:
            case OPCODE_CAL: {
                pending.push_back({position[i], u32(current.dst.index)});
                Inst jump = nvfx_insn_ctor(&current, blank.reg, blank, blank, blank);
                encode(jump, scalarOp(current.op == OPCODE_CAL ? 11 : 9));
                break;
            }
            case OPCODE_ABS:
                finish(moveOp, nvfx_src_abs(a), blank, blank);
                break;
            case OPCODE_SUB:
                finish(vectorOp(3), a, blank, nvfx_src_neg(c));
                break;
            case OPCODE_POW: {
                auto x = nvfx_src_swz(scratch(), 0, 0, 0, 0);
                plain(scalarOp(13), x.reg, NVFX_VP_MASK_X, blank, blank, a, false);
                plain(vectorOp(2), x.reg, NVFX_VP_MASK_X, x, b, blank, false);
                finish(scalarOp(14), blank, blank, x);
                break;
            }
            case OPCODE_LRP: {
                Src t = scratch();
                plain(madOp, t.reg, current.mask, nvfx_src_neg(a), c, c, false);
                plain(madOp, current.dst, current.mask, a, b, t, current.sat);
                break;
            }
            case OPCODE_TEX: {
                Src t = scratch();
                int n = textureWidth(params, a.reg.index);
                if (n) {
                    plain(moveOp, t.reg, 16 - (16 >> n), a, blank, blank, false);
                    Src x = nvfx_src_swz(a, 0, 0, 0, 0);
                    plain(vectorOp(17), t.reg, NVFX_VP_MASK_W, x, x, blank, false);
                    finish(vectorOp(25), nvfx_src_swz(t, 0, n > 1, n == 3 ? 2 : 3, 3), b, blank);
                }
                break;
            }
            default:
                encode(current, nativeOp(current.op));
        }
    }
    for (auto& fix : pending) fix.target = position.at(fix.target);
    branches.splice(branches.end(), pending);
}

void CCompilerVP::routeOutput(Inst& instruction) {
    s32& index = instruction.dst.index;
    if (index >= NV30_VP_INST_DEST_CLP(0) && index <= NV30_VP_INST_DEST_CLP(5)) {
        // Clip distances occupy YZW of the fog and point size results.
        int component = index - NV30_VP_INST_DEST_CLP(0);
        outputs |= 64 << component;
        instruction.mask = NVFX_VP_MASK_Y >> (component % 3);
        index = component < 3 ? NV40_VP_INST_DEST_FOGC : NV40_VP_INST_DEST_PSZ;
    } else if (index >= NV40_VP_INST_DEST_COL0 && index <= NV40_VP_INST_DEST_BFC1)
        outputs |= 5 << ((index - 1) & 1);
    else if (index == NV40_VP_INST_DEST_FOGC || index == NV40_VP_INST_DEST_PSZ)
        outputs |= 1 << (index - 1);
    else if (index >= NV40_VP_INST_DEST_TC(0) && index <= NV40_VP_INST_DEST_TC(7))
        outputs |= 1 << (index + 7);
}

u32 CCompilerVP::operand(const Src& input, u32 slot) {
    auto *words = program.back().data;
    const u32 index = input.reg.index;
    u32 bits = (selectors(input.swz) << 8) | (input.negate << 16);
    if (input.abs) words[0] |= 1u << (21 + slot);
    if (input.indirect)
        words[0] |= (input.indirect_reg << 24) | input.indirect_swz;
    switch (input.reg.type) {
        case NVFXSR_TEMP:
            validateTemp(index);
            return bits | (index << 2) | 1;
        case NVFXSR_CONST:
            constants.push_back({u32(program.size() - 1), index});
            if (input.indirect) words[3] |= 2;
            return bits | 3;
        case NVFXSR_INPUT:
            if (index >= MAX_NV_VERTEX_PROGRAM_INPUTS)
                throw runtime_error("Vertex input register is out of range.");
            inputs |= 1 << index;
            words[1] |= index << NV40_VP_INST_INPUT_SRC_SHIFT;
            if (input.indirect) words[0] |= 1u << 27;
            return bits | 2;
        case NVFXSR_NONE: return bits | 2;
        case NVFXSR_SAMPLER: return bits | (index << 2) | 2;
        default: throw runtime_error("Unsupported vertex source register type.");
    }
}

void CCompilerVP::encode(Inst& instruction, u32 operation) {
    const Reg *attribute = nullptr, *constant = nullptr;
    for (const Src& s : instruction.src) {
        int type = s.reg.type;
        if (type != NVFXSR_INPUT && type != NVFXSR_CONST) continue;
        auto& selected = type == NVFXSR_INPUT ? attribute : constant;
        if (selected && selected->index != s.reg.index)
            throw runtime_error("Vertex instruction uses distinct input or constant registers.");
        selected = &s.reg;
    }
    if (program.size() >= MAX_NV_VERTEX_PROGRAM_INSTRUCTIONS)
        throw runtime_error("Vertex program exceeds the supported Cg limit of " +
                            std::to_string(MAX_NV_VERTEX_PROGRAM_INSTRUCTIONS) + " instructions.");

    program.push_back({});
    u32 *w = program.back().data;
    const bool scalar = operation >= scalarOp(1);
    const Reg& dst = instruction.dst;
    u32 vectorReg = 63, scalarReg = 63, result = NV40_VP_INST_DEST_TEMP;
    switch (dst.type) {
        case NVFXSR_TEMP:
        case NVFXSR_ADDRESS:
            if (dst.type == NVFXSR_TEMP) {
                validateTemp(dst.index);
                if (registers <= dst.index) registers = dst.index + 1;
            }
            (scalar ? scalarReg : vectorReg) = dst.index;
            break;
        case NVFXSR_OUTPUT:
            routeOutput(instruction);
            result = dst.index;
            if (scalar) w[3] |= 1u << 12;
            else w[0] |= 1u << 30;
            break;
        case NVFXSR_NONE: break;
        default: throw runtime_error("Unsupported vertex destination register type.");
    }
    w[0] |= (vectorReg << 15) | (selectors(instruction.cc_swz) << 2)
          | (instruction.cc_cond << 10) | (instruction.cc_test << 13)
          | ((instruction.cc_test_reg | instruction.cc_update_reg) << 25)
          | (instruction.sat << 26);
    if (instruction.cc_update) w[0] |= (1u << 14) | (1u << 29);
    w[1] = operation;
    int shift = scalar ? NV40_VP_INST_SCA_WRITEMASK_SHIFT : NV40_VP_INST_VEC_WRITEMASK_SHIFT;
    w[3] |= (scalarReg << 7) | (result << 2) | (u32(instruction.mask) << shift);

    u32 left = operand(instruction.src[0], 0);
    u32 mid = operand(instruction.src[1], 1);
    u32 right = operand(instruction.src[2], 2);
    w[1] |= (left >> 9) & 255;
    w[2] = (left << 23) | (mid << 6) | ((right >> 11) & 63);
    w[3] |= right << 21;
}
