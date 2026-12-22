#ifndef IW4_MOJO_INTERNAL_H
#define IW4_MOJO_INTERNAL_H

#if !defined(__MOJOSHADER_INTERNAL__)
#error Do not include this header from your applications.
#endif

#include <assert.h>
#include <limits.h>
#include <math.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(_MSC_VER)
#include <malloc.h>
#include <float.h>
typedef intptr_t ssize_t;
#ifndef va_copy
#define va_copy(to,from) ((to) = (from))
#endif
#if _MSC_VER < 1900
#define snprintf _snprintf
#define vsnprintf _vsnprintf
#define isnan _isnan
#define isinf(n) (!_finite(n))
#endif
#define strcasecmp _stricmp
#define strncasecmp _strnicmp
#pragma warning(disable:4100 4389)
#elif defined(__linux__) || defined(__sun) || defined(__APPLE__)
#include <alloca.h>
#include <strings.h>
#include <sys/types.h>
#endif

typedef uint8_t uint8;
typedef uint16_t uint16;
typedef uint32_t uint32;
typedef uint64_t uint64;
typedef int32_t int32;
typedef int64_t int64;
typedef unsigned int uint;

#if defined(MOJOSHADER_USE_SDL_STDLIB)
#if defined(USE_SDL3)
#include <SDL3/SDL_stdinc.h>
#include <SDL3/SDL_endian.h>
#include <SDL3/SDL_loadso.h>
#include <SDL3/SDL_assert.h>
#else
#include <SDL_stdinc.h>
#include <SDL_endian.h>
#include <SDL_loadso.h>
#include <SDL_assert.h>
#endif
#undef assert
#define assert SDL_assert
#define malloc SDL_malloc
#define free SDL_free
#define sscanf SDL_sscanf
#undef snprintf
#define snprintf SDL_snprintf
#undef vsnprintf
#define vsnprintf SDL_vsnprintf
#define acos SDL_acos
#define asin SDL_asin
#define atan SDL_atan
#define atan2 SDL_atan2
#define cos SDL_cos
#define exp SDL_exp
#define floor SDL_floor
#define log SDL_log
#define sin SDL_sin
#define sqrt SDL_sqrt
#undef memcpy
#define memcpy SDL_memcpy
#undef memset
#define memset SDL_memset
#undef memcmp
#define memcmp SDL_memcmp
#undef strlen
#define strlen SDL_strlen
#undef strcmp
#define strcmp SDL_strcmp
#undef strncmp
#define strncmp SDL_strncmp
#undef strchr
#define strchr SDL_strchr
#undef strstr
#define strstr SDL_strstr
#undef strcpy
#define strcpy(out,s) SDL_strlcpy(out,s,1+SDL_strlen(s))
#undef strcat
#define strcat(out,s) SDL_strlcat(out,s,1+SDL_strlen(s))
#undef isalnum
#define isalnum SDL_isalnum
#define dlopen(lib,mode) SDL_LoadObject(lib)
#define dlsym SDL_LoadFunction
#define dlclose SDL_UnloadObject
#define MOJOSHADER_BIG_ENDIAN (SDL_BIG_ENDIAN == SDL_BYTEORDER)
#elif defined(__BYTE_ORDER__)
#define MOJOSHADER_BIG_ENDIAN (__ORDER_BIG_ENDIAN__ == __BYTE_ORDER__)
#elif defined(__linux__)
#include <endian.h>
#define MOJOSHADER_BIG_ENDIAN (__BIG_ENDIAN == __BYTE_ORDER)
#elif defined(__powerpc__) || defined(__POWERPC__)
#define MOJOSHADER_BIG_ENDIAN 1
#else
#define MOJOSHADER_BIG_ENDIAN 0
#endif

#include "mojoshader.h"

#if MOJOSHADER_BIG_ENDIAN
static inline uint16 SWAP16(uint16 word)
{
    return (uint16)((word << 8) | (word >> 8));
}
static inline uint32 SWAP32(uint32 word)
{
    return ((uint32)SWAP16((uint16)word) << 16) | SWAP16((uint16)(word >> 16));
}
#else
#define SWAP16(value) (value)
#define SWAP32(value) (value)
#endif
#define SWAPDBL(value) (value)

#ifdef _WINDOWS
#define ENDLINE_STR "\r\n"
#else
#define ENDLINE_STR "\n"
#endif
#ifdef __GNUC__
#define ISPRINTF(fmt,args) __attribute__((format(printf,fmt,args)))
#else
#define ISPRINTF(fmt,args)
#endif
#define STATICARRAYLEN(a) (sizeof(a)/sizeof(*(a)))
static inline int Min(const int x, const int y) { return y > x ? x : y; }

#ifndef MATCH_MICROSOFT_PREPROCESSOR
#define MATCH_MICROSOFT_PREPROCESSOR 1
#endif
#ifndef SUPPORT_PROFILE_BYTECODE
#define SUPPORT_PROFILE_BYTECODE 1
#endif
#ifndef SUPPORT_PROFILE_ARB1
#define SUPPORT_PROFILE_ARB1 1
#endif
#ifndef SUPPORT_PROFILE_ARB1_NV
#define SUPPORT_PROFILE_ARB1_NV 1
#endif
#ifndef SUPPORT_PROFILE_D3D
#define SUPPORT_PROFILE_D3D 1
#endif
#ifndef SUPPORT_PROFILE_HLSL
#define SUPPORT_PROFILE_HLSL 1
#endif
#ifndef SUPPORT_PROFILE_METAL
#define SUPPORT_PROFILE_METAL 1
#endif
#ifndef SUPPORT_PROFILE_SPIRV
#define SUPPORT_PROFILE_SPIRV 1
#endif
#ifndef SUPPORT_PROFILE_GLSPIRV
#define SUPPORT_PROFILE_GLSPIRV 1
#endif
#ifndef SUPPORT_PROFILE_GLSL
#define SUPPORT_PROFILE_GLSL 1
#endif
#ifndef SUPPORT_PROFILE_GLSL120
#define SUPPORT_PROFILE_GLSL120 1
#endif
#ifndef SUPPORT_PROFILE_GLSLES
#define SUPPORT_PROFILE_GLSLES 1
#endif
#ifndef SUPPORT_PROFILE_GLSLES3
#define SUPPORT_PROFILE_GLSLES3 1
#endif

#if !SUPPORT_PROFILE_ARB1 && SUPPORT_PROFILE_ARB1_NV
#error nv profiles require arb1 profile. Fix your build.
#endif
#if !SUPPORT_PROFILE_GLSL && SUPPORT_PROFILE_GLSL120
#error glsl120 profile requires glsl profile. Fix your build.
#endif
#if !SUPPORT_PROFILE_GLSL && SUPPORT_PROFILE_GLSLES
#error glsles profile requires glsl profile. Fix your build.
#endif
#if !SUPPORT_PROFILE_GLSLES && SUPPORT_PROFILE_GLSLES3
#error glsles3 profile requires glsles profile. Fix your build.
#endif
#if !SUPPORT_PROFILE_SPIRV && SUPPORT_PROFILE_GLSPIRV
#error glspirv profile requires spirv profile. Fix your build.
#endif

#if MOJOSHADER_FORCE_ALLOCATOR
#define MOJOSHADER_internal_malloc NULL
#define MOJOSHADER_internal_free NULL
#else
void *MOJOSHADERCALL MOJOSHADER_internal_malloc(int, void *);
void MOJOSHADERCALL MOJOSHADER_internal_free(void *, void *);
#endif
extern MOJOSHADER_parseData MOJOSHADER_out_of_mem_data;
extern MOJOSHADER_error MOJOSHADER_out_of_mem_error;
size_t MOJOSHADER_printFloat(char *, size_t, float);

typedef struct BufferBlock {
    uint8 *data;
    size_t bytes;
    struct BufferBlock *next;
} BufferBlock;

typedef struct Buffer {
    size_t total_bytes;
    BufferBlock *head, *tail;
    size_t block_size;
    MOJOSHADER_malloc m;
    MOJOSHADER_free f;
    void *d;
} Buffer;

Buffer *buffer_create(size_t, MOJOSHADER_malloc, MOJOSHADER_free, void *);
char *buffer_reserve(Buffer *, const size_t);
int buffer_append(Buffer *, const void *, size_t);
int buffer_append_va(Buffer *, const char *, va_list);
int buffer_append_fmt(Buffer *, const char *, ...) ISPRINTF(2,3);
void buffer_patch(Buffer *, const size_t, const void *, const size_t);
size_t buffer_size(Buffer *);
char *buffer_merge(Buffer **, const size_t, size_t *);
char *buffer_flatten(Buffer *);
void buffer_empty(Buffer *);
void buffer_destroy(Buffer *);

typedef struct ErrorList ErrorList;
ErrorList *errorlist_create(MOJOSHADER_malloc, MOJOSHADER_free, void *);
int errorlist_add(ErrorList *, const char *, const int, const char *);
int errorlist_add_fmt(ErrorList *, const char *, const int, const char *, ...) ISPRINTF(4,5);
int errorlist_add_va(ErrorList *, const char *, const int, const char *, va_list);
int errorlist_count(ErrorList *);
MOJOSHADER_error *errorlist_flatten(ErrorList *);
void errorlist_destroy(ErrorList *);

typedef struct HashTable HashTable;
typedef HashTable StringMap;
typedef uint32 (*HashTable_HashFn)(const void *, void *);
typedef int (*HashTable_KeyMatchFn)(const void *, const void *, void *);
typedef void (*HashTable_NukeFn)(const void *, const void *, const void *, void *);
HashTable *hash_create(void *, const HashTable_HashFn, const HashTable_KeyMatchFn,
                       const HashTable_NukeFn, const int, MOJOSHADER_malloc,
                       MOJOSHADER_free, void *);
int hash_find(const HashTable *, const void *, const void **);
int hash_iter(const HashTable *, const void *, const void **, void **);
int hash_iter_keys(const HashTable *, const void **, void **);
int hash_insert(HashTable *, const void *, const void *);
int hash_remove(HashTable *, const void *, const void *);
void hash_destroy(HashTable *, const void *);
uint32 hash_hash_string(const void *, void *);
int hash_keymatch_string(const void *, const void *, void *);
StringMap *stringmap_create(const int, MOJOSHADER_malloc, MOJOSHADER_free, void *);
int stringmap_insert(StringMap *, const char *, const char *);
int stringmap_find(const StringMap *, const char *, const char **);
int stringmap_remove(StringMap *, const char *);
void stringmap_destroy(StringMap *);

typedef struct StringCache StringCache;
StringCache *stringcache_create(MOJOSHADER_malloc, MOJOSHADER_free, void *);
const char *stringcache(StringCache *, const char *);
const char *stringcache_fmt(StringCache *, const char *, ...);
const char *stringcache_len(StringCache *, const char *, const unsigned int);
int stringcache_iscached(StringCache *, const char *);
void stringcache_destroy(StringCache *);

enum {
    MAX_SHADER_MAJOR = 3, MAX_SHADER_MINOR = 255,
    CTAB_ID = 0x42415443, CTAB_SIZE = 28, CINFO_SIZE = 20,
    CTYPEINFO_SIZE = 16, CMEMBERINFO_SIZE = 8,
    CLIT_ID = 0x54494c43, FXLC_ID = 0x434c5846,
    PRES_ID = 0x53455250, PRSI_ID = 0x49535250,
    MOD_SATURATE = 1, MOD_PP = 2, MOD_CENTROID = 4,
    OPCODE_RCP = 6, OPCODE_RSQ = 7, OPCODE_RET = 28,
    OPCODE_IF = 40, OPCODE_IFC = 41, OPCODE_BREAK = 44,
    OPCODE_BREAKC = 45, OPCODE_TEXLD = 66, OPCODE_SETP = 94,
    CONTROL_TEXLD = 0, CONTROL_TEXLDP, CONTROL_TEXLDB
};

typedef enum {
    REG_TYPE_TEMP, REG_TYPE_INPUT, REG_TYPE_CONST, REG_TYPE_ADDRESS,
    REG_TYPE_TEXTURE = REG_TYPE_ADDRESS,
    REG_TYPE_RASTOUT, REG_TYPE_ATTROUT, REG_TYPE_TEXCRDOUT,
    REG_TYPE_OUTPUT = REG_TYPE_TEXCRDOUT,
    REG_TYPE_CONSTINT, REG_TYPE_COLOROUT, REG_TYPE_DEPTHOUT,
    REG_TYPE_SAMPLER, REG_TYPE_CONST2, REG_TYPE_CONST3, REG_TYPE_CONST4,
    REG_TYPE_CONSTBOOL, REG_TYPE_LOOP, REG_TYPE_TEMPFLOAT16,
    REG_TYPE_MISCTYPE, REG_TYPE_LABEL, REG_TYPE_PREDICATE,
    REG_TYPE_MAX = REG_TYPE_PREDICATE
} RegisterType;

typedef enum { TEXTURE_TYPE_2D = 2, TEXTURE_TYPE_CUBE, TEXTURE_TYPE_VOLUME } TextureType;
typedef enum {
    RASTOUT_TYPE_POSITION, RASTOUT_TYPE_FOG, RASTOUT_TYPE_POINT_SIZE,
    RASTOUT_TYPE_MAX = RASTOUT_TYPE_POINT_SIZE
} RastOutType;
typedef enum {
    MISCTYPE_TYPE_POSITION, MISCTYPE_TYPE_FACE, MISCTYPE_TYPE_MAX = MISCTYPE_TYPE_FACE
} MiscTypeType;
typedef enum {
    SRCMOD_NONE, SRCMOD_NEGATE, SRCMOD_BIAS, SRCMOD_BIASNEGATE,
    SRCMOD_SIGN, SRCMOD_SIGNNEGATE, SRCMOD_COMPLEMENT,
    SRCMOD_X2, SRCMOD_X2NEGATE, SRCMOD_DZ, SRCMOD_DW, SRCMOD_ABS,
    SRCMOD_ABSNEGATE, SRCMOD_NOT, SRCMOD_TOTAL
} SourceMod;

typedef struct {
    const uint32 *token;
    int regnum, relative, writemask;
    int writemask0, writemask1, writemask2, writemask3, orig_writemask;
    int result_mod, result_shift;
    RegisterType regtype;
} DestArgInfo;

static inline int scalar_register(const MOJOSHADER_shaderType stage,
                                  const RegisterType bank, const int index)
{
    return bank == REG_TYPE_LOOP || bank == REG_TYPE_CONSTBOOL ||
           bank == REG_TYPE_DEPTHOUT ||
           (bank == REG_TYPE_PREDICATE && stage == MOJOSHADER_TYPE_PIXEL) ||
           (bank == REG_TYPE_MISCTYPE && index == MISCTYPE_TYPE_FACE) ||
           (bank == REG_TYPE_RASTOUT && (index == RASTOUT_TYPE_FOG ||
                                          index == RASTOUT_TYPE_POINT_SIZE));
}

#if SUPPORT_PROFILE_SPIRV
typedef struct SpirvPatchEntry { uint32 offset; int32 location; } SpirvPatchEntry;
typedef struct SpirvPatchTable {
    SpirvPatchEntry vpflip, array_vec4, array_ivec4, array_bool, samplers[16];
    int32 location_count;
    uint32 pointcoord_var_offset, pointcoord_load_offset;
    uint32 tid_pvec2i, tid_vec2, tid_pvec4i;
    uint32 tid_vec4, tid_ivec4, tid_uvec4, tid_vec4_p, tid_ivec4_p, tid_uvec4_p;
    uint32 attrib_type_offsets[MOJOSHADER_USAGE_TOTAL][16];
    struct {
        uint32 num_loads, *load_types, *load_opcodes;
    } attrib_type_load_offsets[MOJOSHADER_USAGE_TOTAL][16];
    uint32 attrib_offsets[MOJOSHADER_USAGE_TOTAL][16], output_offsets[16];
} SpirvPatchTable;
void MOJOSHADER_spirv_link_attributes(const MOJOSHADER_parseData *,
                                       const MOJOSHADER_parseData *, int);
#endif
#endif

// Re-include for D3D9 token order. The parser and profile declarations share these entries.
#if defined(MOJOSHADER_DO_INSTRUCTION_TABLE) && MOJOSHADER_DO_INSTRUCTION_TABLE
#define MOJO_PLAIN(op,form,cost,stage) INSTRUCTION(op,#op,cost,form,MOJOSHADER_TYPE_##stage,15)
#define MOJO_STATE(op,form,cost,stage) INSTRUCTION_STATE(op,#op,cost,form,MOJOSHADER_TYPE_##stage,15)
#define MOJO_EMPTY(handler,op,cost) handler(op,#op,cost,NULL,MOJOSHADER_TYPE_ANY,15)
#define MOJO_GAP INSTRUCTION(RESERVED,0,0,NULL,MOJOSHADER_TYPE_UNKNOWN,15)

MOJO_EMPTY(INSTRUCTION, NOP, 1)
MOJO_PLAIN(MOV, DS, 1, ANY)
MOJO_PLAIN(ADD, DSS, 1, ANY)
MOJO_PLAIN(SUB, DSS, 1, ANY)
MOJO_PLAIN(MAD, DSSS, 1, ANY)
MOJO_PLAIN(MUL, DSS, 1, ANY)
MOJO_STATE(RCP, DS, 1, ANY)
MOJO_STATE(RSQ, DS, 1, ANY)
MOJO_PLAIN(DP3, DSS, 1, ANY)
MOJO_STATE(DP4, DSS, 1, ANY)
MOJO_PLAIN(MIN, DSS, 1, ANY)
MOJO_PLAIN(MAX, DSS, 1, ANY)
MOJO_PLAIN(SLT, DSS, 1, ANY)
MOJO_PLAIN(SGE, DSS, 1, ANY)
MOJO_PLAIN(EXP, DS, 1, ANY)
MOJO_STATE(LOG, DS, 1, ANY)
MOJO_PLAIN(LIT, DS, 3, ANY)
MOJO_PLAIN(DST, DSS, 1, VERTEX)
MOJO_PLAIN(LRP, DSSS, 2, ANY)
MOJO_STATE(FRC, DS, 1, ANY)
MOJO_STATE(M4X4, DSS, 4, ANY)
INSTRUCTION_STATE(M4X3,"M4X3",3,DSS,MOJOSHADER_TYPE_ANY,7)
MOJO_STATE(M3X4, DSS, 4, ANY)
INSTRUCTION_STATE(M3X3,"M3X3",3,DSS,MOJOSHADER_TYPE_ANY,7)
INSTRUCTION_STATE(M3X2,"M3X2",2,DSS,MOJOSHADER_TYPE_ANY,3)
MOJO_STATE(CALL, S, 2, ANY)
MOJO_STATE(CALLNZ, SS, 3, ANY)
MOJO_STATE(LOOP, SS, 3, ANY)
MOJO_EMPTY(INSTRUCTION_STATE, RET, 1)
MOJO_EMPTY(INSTRUCTION_STATE, ENDLOOP, 2)
MOJO_STATE(LABEL, S, 0, ANY)
MOJO_STATE(DCL, DCL, 0, ANY)
MOJO_STATE(POW, DSS, 3, ANY)
MOJO_PLAIN(CRS, DSS, 2, ANY)
MOJO_PLAIN(SGN, DSSS, 3, ANY)
MOJO_PLAIN(ABS, DS, 1, ANY)
MOJO_PLAIN(NRM, DS, 3, ANY)
MOJO_STATE(SINCOS, SINCOS, 8, ANY)
MOJO_STATE(REP, S, 3, ANY)
MOJO_EMPTY(INSTRUCTION_STATE, ENDREP, 2)
MOJO_STATE(IF, S, 3, ANY)
INSTRUCTION_STATE(IFC,"IF",3,SS,MOJOSHADER_TYPE_ANY,15)
MOJO_EMPTY(INSTRUCTION, ELSE, 1)
MOJO_EMPTY(INSTRUCTION, ENDIF, 1)
MOJO_EMPTY(INSTRUCTION_STATE, BREAK, 1)
INSTRUCTION_STATE(BREAKC,"BREAK",3,SS,MOJOSHADER_TYPE_ANY,15)
MOJO_STATE(MOVA, DS, 1, VERTEX)
MOJO_STATE(DEFB, DEFB, 0, ANY)
MOJO_STATE(DEFI, DEFI, 0, ANY)

MOJO_GAP
#ifndef MOJOSHADER_UNIQUE_OPCODES
MOJO_GAP MOJO_GAP MOJO_GAP MOJO_GAP
MOJO_GAP MOJO_GAP MOJO_GAP MOJO_GAP MOJO_GAP
MOJO_GAP MOJO_GAP MOJO_GAP MOJO_GAP MOJO_GAP
#endif

MOJO_STATE(TEXCRD, TEXCRD, 1, PIXEL)
MOJO_STATE(TEXKILL, D, 2, PIXEL)
MOJO_STATE(TEXLD, TEXLD, 1, PIXEL)
MOJO_STATE(TEXBEM, DS, 1, PIXEL)
MOJO_STATE(TEXBEML, DS, 2, PIXEL)
MOJO_PLAIN(TEXREG2AR, DS, 1, PIXEL)
MOJO_PLAIN(TEXREG2GB, DS, 1, PIXEL)
MOJO_STATE(TEXM3X2PAD, DS, 1, PIXEL)
MOJO_STATE(TEXM3X2TEX, DS, 1, PIXEL)
MOJO_STATE(TEXM3X3PAD, DS, 1, PIXEL)
MOJO_STATE(TEXM3X3TEX, DS, 1, PIXEL)
#ifndef MOJOSHADER_UNIQUE_OPCODES
MOJO_GAP
#endif
MOJO_STATE(TEXM3X3SPEC, DSS, 1, PIXEL)
MOJO_STATE(TEXM3X3VSPEC, DS, 1, PIXEL)
MOJO_PLAIN(EXPP, DS, 1, ANY)
MOJO_STATE(LOGP, DS, 1, ANY)
MOJO_STATE(CND, DSSS, 1, PIXEL)
MOJO_STATE(DEF, DEF, 0, ANY)
MOJO_PLAIN(TEXREG2RGB, DS, 1, PIXEL)
MOJO_PLAIN(TEXDP3TEX, DS, 1, PIXEL)
MOJO_PLAIN(TEXM3X2DEPTH, DS, 1, PIXEL)
MOJO_PLAIN(TEXDP3, DS, 1, PIXEL)
MOJO_STATE(TEXM3X3, DS, 1, PIXEL)
MOJO_PLAIN(TEXDEPTH, D, 1, PIXEL)
MOJO_STATE(CMP, DSSS, 1, PIXEL)
MOJO_PLAIN(BEM, DSS, 2, PIXEL)
MOJO_STATE(DP2ADD, DSSS, 2, PIXEL)
MOJO_PLAIN(DSX, DS, 2, PIXEL)
MOJO_PLAIN(DSY, DS, 2, PIXEL)
MOJO_PLAIN(TEXLDD, DSSSS, 3, PIXEL)
MOJO_STATE(SETP, DSS, 1, ANY)
MOJO_STATE(TEXLDL, DSS, 2, ANY)
MOJO_STATE(BREAKP, S, 3, ANY)

#undef MOJO_GAP
#undef MOJO_EMPTY
#undef MOJO_STATE
#undef MOJO_PLAIN
#undef INSTRUCTION
#undef INSTRUCTION_STATE
#undef MOJOSHADER_UNIQUE_OPCODES
#undef MOJOSHADER_DO_INSTRUCTION_TABLE
#endif
