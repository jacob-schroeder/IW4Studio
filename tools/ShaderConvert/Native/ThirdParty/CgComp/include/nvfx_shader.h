#pragma once
#include "types.h"

enum {
    NVFXSR_NONE, NVFXSR_OUTPUT, NVFXSR_INPUT, NVFXSR_TEMP,
    NVFXSR_CONST = 5, NVFXSR_IMM, NVFXSR_RELOCATED, NVFXSR_SAMPLER, NVFXSR_ADDRESS
};
enum {
    NVFX_COND_FL, NVFX_COND_LT, NVFX_COND_EQ, NVFX_COND_LE,
    NVFX_COND_GT, NVFX_COND_NE, NVFX_COND_GE, NVFX_COND_TR
};
enum { NVFX_SWZ_X, NVFX_SWZ_Y, NVFX_SWZ_Z, NVFX_SWZ_W, NVFX_SWZ_IDENTITY = 0xe4 };
enum {
    NVFX_FP_MASK_X = 1, NVFX_FP_MASK_Y = 2, NVFX_FP_MASK_Z = 4, NVFX_FP_MASK_W = 8,
    NVFX_VP_MASK_W = 1, NVFX_VP_MASK_Z = 2, NVFX_VP_MASK_Y = 4, NVFX_VP_MASK_X = 8,
    NVFX_VP_MASK_ALL = 15, NVFX_FP_MASK_ALL = 15
};

enum nvfx_opcode {
    OPCODE_NOP, OPCODE_ABS, OPCODE_ADD, OPCODE_AND, OPCODE_ARA, OPCODE_ARL, OPCODE_ARL_NV,
    OPCODE_ARR, OPCODE_BGNLOOP, OPCODE_BGNSUB, OPCODE_BRA, OPCODE_BRK, OPCODE_CAL,
    OPCODE_CMP, OPCODE_CONT, OPCODE_COS, OPCODE_DDX, OPCODE_DDY, OPCODE_DIV,
    OPCODE_DP2, OPCODE_DP2A, OPCODE_DP3, OPCODE_DP4, OPCODE_DPH, OPCODE_DST, OPCODE_ELSE,
    OPCODE_EMIT_VERTEX, OPCODE_END, OPCODE_END_PRIMITIVE, OPCODE_ENDIF, OPCODE_ENDLOOP,
    OPCODE_ENDSUB, OPCODE_EX2, OPCODE_EXP, OPCODE_FLR, OPCODE_FRC, OPCODE_IF,
    OPCODE_KIL, OPCODE_KIL_NV, OPCODE_LG2, OPCODE_LIT, OPCODE_LOG, OPCODE_LRP, OPCODE_MAD,
    OPCODE_MAX, OPCODE_MIN, OPCODE_MOV, OPCODE_MUL, OPCODE_NOISE1, OPCODE_NOISE2,
    OPCODE_NOISE3, OPCODE_NOISE4, OPCODE_NOT, OPCODE_NRM3, OPCODE_NRM4, OPCODE_OR,
    OPCODE_PK2H, OPCODE_PK2US, OPCODE_PK4B, OPCODE_PK4UB, OPCODE_POW, OPCODE_POPA,
    OPCODE_PRINT, OPCODE_PUSHA, OPCODE_RCC, OPCODE_RCP, OPCODE_RET, OPCODE_RFL, OPCODE_RSQ,
    OPCODE_SCS, OPCODE_SEQ, OPCODE_SFL, OPCODE_SGE, OPCODE_SGT, OPCODE_SIN, OPCODE_SLE,
    OPCODE_SLT, OPCODE_SNE, OPCODE_SSG, OPCODE_STR, OPCODE_SUB, OPCODE_SWZ, OPCODE_TEX,
    OPCODE_TXB, OPCODE_TXD, OPCODE_TXL, OPCODE_TXP, OPCODE_TXP_NV, OPCODE_TRUNC,
    OPCODE_UP2H, OPCODE_UP2US, OPCODE_UP4B, OPCODE_UP4UB, OPCODE_X2D, OPCODE_XOR,
    OPCODE_XPD, OPCODE_BGNREP, OPCODE_ENDREP, MAX_OPCODE
};

struct nvfx_relocation { u32 location, target; };

struct nvfx_reg {
    s8 type;
    s32 index;
    u8 is_fp16;
};

struct nvfx_src {
    nvfx_reg reg;
    u8 indirect:1, indirect_reg:1, indirect_swz:2, negate:1, abs:1;
    u8 swz[4];
};

struct nvfx_insn {
    u8 op;
    s8 scale;
    s32 tex_unit, tex_target;
    u8 mask, precision, cc_swz[4];
    u8 sat:1, cc_update:1, cc_update_reg:1, cc_cond:3, cc_test:1, cc_test_reg:1;
    u8 disable_pc:1;
    nvfx_reg dst;
    nvfx_src src[3];
};

inline nvfx_reg nvfx_reg(s32 type, s32 index) {
    return {static_cast<s8>(type), index, 0};
}

inline nvfx_src nvfx_src(struct nvfx_reg reg) {
    return {reg, 0, 0, 0, 0, 0, {0,1,2,3}};
}

inline nvfx_insn nvfx_insn(boolean sat, u32 op, s32 unit, s32 target,
                           struct nvfx_reg dst, u32 mask, struct nvfx_src s0,
                           struct nvfx_src s1, struct nvfx_src s2) {
    return {static_cast<u8>(op), 0, unit, target, static_cast<u8>(mask), FLOAT32,
            {0,1,2,3}, static_cast<u8>(sat), 0, 0, NVFX_COND_TR, 0, 0, 0, dst, {s0,s1,s2}};
}

inline struct nvfx_insn nvfx_insn_ctor(struct nvfx_insn *insn, struct nvfx_reg dst,
                                        struct nvfx_src s0, struct nvfx_src s1, struct nvfx_src s2) {
    auto result = *insn;
    result.dst = dst;
    result.src[0] = s0;
    result.src[1] = s1;
    result.src[2] = s2;
    return result;
}

inline struct nvfx_src nvfx_src_swz(struct nvfx_src src, s32 x, s32 y, s32 z, s32 w) {
    const u8 order[] = {src.swz[x], src.swz[y], src.swz[z], src.swz[w]};
    memcpy(src.swz, order, sizeof order);
    return src;
}

inline struct nvfx_src nvfx_src_abs(struct nvfx_src src) {
    src.abs = true;
    return src;
}

inline struct nvfx_src nvfx_src_neg(struct nvfx_src src) {
    src.negate ^= 1;
    return src;
}
