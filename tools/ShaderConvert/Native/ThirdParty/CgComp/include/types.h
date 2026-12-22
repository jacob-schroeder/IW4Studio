#pragma once
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <float.h>

typedef int8_t s8;
typedef int16_t s16;
typedef int32_t s32;
typedef long long s64;
typedef uint8_t u8;
typedef uint16_t u16;
typedef uint32_t u32;
typedef unsigned long long u64;
typedef float f32;
typedef double f64;

enum { FLOAT32, FLOAT16, FIXED12 };

#ifndef boolean
#define boolean char
#endif
#ifndef FALSE
#define FALSE 0
#endif
#ifndef TRUE
#define TRUE 1
#endif

#ifdef _MSC_VER
#define strcasecmp _stricmp
#define strncasecmp _strnicmp
#else
#include <strings.h>
#define stricmp strcasecmp
#define strnicmp strncasecmp
#endif

typedef struct rsx_vp {
    u16 magic, _pad0, num_regs, num_attr, num_const, num_insn;
    u32 attr_off, const_off, ucode_off, input_mask, output_mask;
    u16 const_start, insn_start;
} rsxVertexProgram;

typedef struct rsx_fp {
    u16 magic, _pad0, num_regs, num_attr, num_const, num_insn;
    u32 attr_off, const_off, ucode_off, fp_control;
    u16 texcoords, texcoord2D, texcoord3D, _pad1;
    u32 input_mask, reloc_count, reloc_off;
} rsxFragmentProgram;

typedef struct rsx_fp_reloc { u32 index, offset; } rsxFragmentProgramRelocation;

typedef struct rsx_attrib {
    u32 name_off, index;
    u8 type, _pad0[3];
} rsxProgramAttrib;

typedef struct rsx_const {
    u32 name_off, index;
    u8 type, is_internal, count, _pad0;
    union { u32 u; f32 f; } values[4];
} rsxProgramConst;

typedef struct rsx_constoffset_table { u32 num, offset[]; } rsxConstOffsetTable;
