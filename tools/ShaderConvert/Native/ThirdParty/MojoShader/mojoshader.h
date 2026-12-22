/* MojoShader API by Ryan C. Gordon. See LICENSE.txt. */
#if !defined(_INCL_MOJOSHADER_H_)
#define _INCL_MOJOSHADER_H_

#if defined(_WIN32)
#ifndef MOJOSHADERCALL
#define MOJOSHADERCALL __cdecl
#endif
#ifndef DECLSPEC
#define DECLSPEC __declspec(dllexport)
#endif
#endif
#ifndef MOJOSHADERCALL
#define MOJOSHADERCALL
#endif
#ifndef DECLSPEC
#define DECLSPEC
#endif
#if defined(__GNUC__) && !defined(MOJOSHADERNAMELESS)
#define MOJOSHADERNAMELESS __extension__
#endif
#ifndef MOJOSHADERNAMELESS
#define MOJOSHADERNAMELESS
#endif

#if !defined(MOJOSHADER_NO_VERSION_INCLUDE)
#include "mojoshader_version.h"
#endif
#ifndef MOJOSHADER_CHANGESET
#define MOJOSHADER_CHANGESET "???"
#endif
#ifndef MOJOSHADER_VERSION
#define MOJOSHADER_VERSION -1
#endif

#define MOJOSHADER_PROFILE_BYTECODE "bytecode"
#define MOJOSHADER_PROFILE_ARB1 "arb1"
#define MOJOSHADER_PROFILE_NV2 "nv2"
#define MOJOSHADER_PROFILE_NV3 "nv3"
#define MOJOSHADER_PROFILE_NV4 "nv4"
#define MOJOSHADER_PROFILE_D3D "d3d"
#define MOJOSHADER_PROFILE_HLSL "hlsl"
#define MOJOSHADER_PROFILE_METAL "metal"
#define MOJOSHADER_PROFILE_SPIRV "spirv"
#define MOJOSHADER_PROFILE_GLSPIRV "glspirv"
#define MOJOSHADER_PROFILE_GLSL "glsl"
#define MOJOSHADER_PROFILE_GLSL120 "glsl120"
#define MOJOSHADER_PROFILE_GLSLES "glsles"
#define MOJOSHADER_PROFILE_GLSLES3 "glsles3"

#ifdef __cplusplus
extern "C" {
#endif

DECLSPEC const char *MOJOSHADER_changeset(void);
DECLSPEC int MOJOSHADER_version(void), MOJOSHADER_maxShaderModel(const char *profile);

typedef void (MOJOSHADERCALL *MOJOSHADER_free)(void *, void *);
typedef void *(MOJOSHADERCALL *MOJOSHADER_malloc)(int, void *);

#define MOJOSHADER_POSITION_AFTER (-1)
#define MOJOSHADER_POSITION_BEFORE (-2)
#define MOJOSHADER_POSITION_NONE (-3)

typedef struct MOJOSHADER_error {
    const char *error, *filename;
    int error_position;
} MOJOSHADER_error;

typedef enum {
    MOJOSHADER_TYPE_UNKNOWN, MOJOSHADER_TYPE_PIXEL = 1,
    MOJOSHADER_TYPE_VERTEX = 2, MOJOSHADER_TYPE_GEOMETRY = 4,
    MOJOSHADER_TYPE_ANY = 2147483647
} MOJOSHADER_shaderType;

typedef enum {
    MOJOSHADER_USAGE_UNKNOWN = -1,
    MOJOSHADER_USAGE_POSITION, MOJOSHADER_USAGE_BLENDWEIGHT, MOJOSHADER_USAGE_BLENDINDICES,
    MOJOSHADER_USAGE_NORMAL, MOJOSHADER_USAGE_POINTSIZE, MOJOSHADER_USAGE_TEXCOORD,
    MOJOSHADER_USAGE_TANGENT, MOJOSHADER_USAGE_BINORMAL, MOJOSHADER_USAGE_TESSFACTOR,
    MOJOSHADER_USAGE_POSITIONT, MOJOSHADER_USAGE_COLOR, MOJOSHADER_USAGE_FOG,
    MOJOSHADER_USAGE_DEPTH, MOJOSHADER_USAGE_SAMPLE, MOJOSHADER_USAGE_TOTAL
} MOJOSHADER_usage;

typedef struct MOJOSHADER_swizzle {
    MOJOSHADER_usage usage;
    unsigned index;
    unsigned char swizzles[4];
} MOJOSHADER_swizzle;

typedef struct MOJOSHADER_attribute {
    MOJOSHADER_usage usage;
    int index;
    const char *name;
} MOJOSHADER_attribute;

typedef enum {
    MOJOSHADER_SAMPLER_UNKNOWN = -1, MOJOSHADER_SAMPLER_2D,
    MOJOSHADER_SAMPLER_CUBE, MOJOSHADER_SAMPLER_VOLUME
} MOJOSHADER_samplerType;

typedef struct MOJOSHADER_samplerMap {
    int index;
    MOJOSHADER_samplerType type;
} MOJOSHADER_samplerMap;

typedef struct MOJOSHADER_sampler {
    MOJOSHADER_samplerType type;
    int index;
    const char *name;
    int texbem;
} MOJOSHADER_sampler;

typedef enum {
    MOJOSHADER_UNIFORM_UNKNOWN = -1, MOJOSHADER_UNIFORM_FLOAT,
    MOJOSHADER_UNIFORM_INT, MOJOSHADER_UNIFORM_BOOL
} MOJOSHADER_uniformType;

typedef struct MOJOSHADER_constant {
    MOJOSHADER_uniformType type;
    int index;
    union { float f[4]; int i[4]; int b; } value;
} MOJOSHADER_constant;

typedef struct MOJOSHADER_uniform {
    MOJOSHADER_uniformType type;
    int index, array_count, constant;
    const char *name;
} MOJOSHADER_uniform;

typedef enum {
    MOJOSHADER_SYMTYPE_VOID, MOJOSHADER_SYMTYPE_BOOL, MOJOSHADER_SYMTYPE_INT,
    MOJOSHADER_SYMTYPE_FLOAT, MOJOSHADER_SYMTYPE_STRING, MOJOSHADER_SYMTYPE_TEXTURE,
    MOJOSHADER_SYMTYPE_TEXTURE1D, MOJOSHADER_SYMTYPE_TEXTURE2D, MOJOSHADER_SYMTYPE_TEXTURE3D,
    MOJOSHADER_SYMTYPE_TEXTURECUBE, MOJOSHADER_SYMTYPE_SAMPLER, MOJOSHADER_SYMTYPE_SAMPLER1D,
    MOJOSHADER_SYMTYPE_SAMPLER2D, MOJOSHADER_SYMTYPE_SAMPLER3D, MOJOSHADER_SYMTYPE_SAMPLERCUBE,
    MOJOSHADER_SYMTYPE_PIXELSHADER, MOJOSHADER_SYMTYPE_VERTEXSHADER,
    MOJOSHADER_SYMTYPE_PIXELFRAGMENT, MOJOSHADER_SYMTYPE_VERTEXFRAGMENT,
    MOJOSHADER_SYMTYPE_UNSUPPORTED, MOJOSHADER_SYMTYPE_TOTAL
} MOJOSHADER_symbolType;

typedef enum {
    MOJOSHADER_SYMCLASS_SCALAR, MOJOSHADER_SYMCLASS_VECTOR,
    MOJOSHADER_SYMCLASS_MATRIX_ROWS, MOJOSHADER_SYMCLASS_MATRIX_COLUMNS,
    MOJOSHADER_SYMCLASS_OBJECT, MOJOSHADER_SYMCLASS_STRUCT, MOJOSHADER_SYMCLASS_TOTAL
} MOJOSHADER_symbolClass;

typedef enum {
    MOJOSHADER_SYMREGSET_BOOL, MOJOSHADER_SYMREGSET_INT4, MOJOSHADER_SYMREGSET_FLOAT4,
    MOJOSHADER_SYMREGSET_SAMPLER, MOJOSHADER_SYMREGSET_TOTAL
} MOJOSHADER_symbolRegisterSet;

typedef struct MOJOSHADER_symbolTypeInfo {
    MOJOSHADER_symbolClass parameter_class;
    MOJOSHADER_symbolType parameter_type;
    unsigned rows, columns, elements, member_count;
    struct MOJOSHADER_symbolStructMember *members;
} MOJOSHADER_symbolTypeInfo;

typedef struct MOJOSHADER_symbolStructMember {
    const char *name;
    MOJOSHADER_symbolTypeInfo info;
} MOJOSHADER_symbolStructMember;

typedef struct MOJOSHADER_symbol {
    const char *name;
    MOJOSHADER_symbolRegisterSet register_set;
    unsigned register_index, register_count;
    MOJOSHADER_symbolTypeInfo info;
} MOJOSHADER_symbol;

typedef enum MOJOSHADER_preshaderOperandType {
    MOJOSHADER_PRESHADEROPERAND_INPUT, MOJOSHADER_PRESHADEROPERAND_OUTPUT,
    MOJOSHADER_PRESHADEROPERAND_LITERAL, MOJOSHADER_PRESHADEROPERAND_TEMP
} MOJOSHADER_preshaderOperandType;

typedef struct MOJOSHADER_preshaderOperand {
    MOJOSHADER_preshaderOperandType type;
    unsigned index, array_register_count, *array_registers;
} MOJOSHADER_preshaderOperand;

typedef enum MOJOSHADER_preshaderOpcode {
    MOJOSHADER_PRESHADEROP_NOP, MOJOSHADER_PRESHADEROP_MOV,
    MOJOSHADER_PRESHADEROP_NEG, MOJOSHADER_PRESHADEROP_RCP,
    MOJOSHADER_PRESHADEROP_FRC, MOJOSHADER_PRESHADEROP_EXP,
    MOJOSHADER_PRESHADEROP_LOG, MOJOSHADER_PRESHADEROP_RSQ,
    MOJOSHADER_PRESHADEROP_SIN, MOJOSHADER_PRESHADEROP_COS,
    MOJOSHADER_PRESHADEROP_ASIN, MOJOSHADER_PRESHADEROP_ACOS,
    MOJOSHADER_PRESHADEROP_ATAN, MOJOSHADER_PRESHADEROP_MIN,
    MOJOSHADER_PRESHADEROP_MAX, MOJOSHADER_PRESHADEROP_LT,
    MOJOSHADER_PRESHADEROP_GE, MOJOSHADER_PRESHADEROP_ADD,
    MOJOSHADER_PRESHADEROP_MUL, MOJOSHADER_PRESHADEROP_ATAN2,
    MOJOSHADER_PRESHADEROP_DIV, MOJOSHADER_PRESHADEROP_CMP,
    MOJOSHADER_PRESHADEROP_MOVC, MOJOSHADER_PRESHADEROP_DOT,
    MOJOSHADER_PRESHADEROP_NOISE, MOJOSHADER_PRESHADEROP_SCALAR_OPS,
    MOJOSHADER_PRESHADEROP_MIN_SCALAR = MOJOSHADER_PRESHADEROP_SCALAR_OPS,
    MOJOSHADER_PRESHADEROP_MAX_SCALAR,
    MOJOSHADER_PRESHADEROP_LT_SCALAR, MOJOSHADER_PRESHADEROP_GE_SCALAR,
    MOJOSHADER_PRESHADEROP_ADD_SCALAR, MOJOSHADER_PRESHADEROP_MUL_SCALAR,
    MOJOSHADER_PRESHADEROP_ATAN2_SCALAR, MOJOSHADER_PRESHADEROP_DIV_SCALAR,
    MOJOSHADER_PRESHADEROP_DOT_SCALAR, MOJOSHADER_PRESHADEROP_NOISE_SCALAR
} MOJOSHADER_preshaderOpcode;

typedef struct MOJOSHADER_preshaderInstruction {
    MOJOSHADER_preshaderOpcode opcode;
    unsigned element_count, operand_count;
    MOJOSHADER_preshaderOperand operands[4];
} MOJOSHADER_preshaderInstruction;

typedef struct MOJOSHADER_preshader {
    unsigned literal_count;
    double *literals;
    unsigned temp_count, symbol_count;
    MOJOSHADER_symbol *symbols;
    unsigned instruction_count;
    MOJOSHADER_preshaderInstruction *instructions;
    unsigned register_count;
    float *registers;
    MOJOSHADER_malloc malloc;
    MOJOSHADER_free free;
    void *malloc_data;
} MOJOSHADER_preshader;

typedef struct MOJOSHADER_parseData {
    int error_count;
    MOJOSHADER_error *errors;
    const char *profile, *output;
    int output_len, instruction_count;
    MOJOSHADER_shaderType shader_type;
    int major_ver, minor_ver;
    const char *mainfn;
    int uniform_count;
    MOJOSHADER_uniform *uniforms;
    int constant_count;
    MOJOSHADER_constant *constants;
    int sampler_count;
    MOJOSHADER_sampler *samplers;
    int attribute_count;
    MOJOSHADER_attribute *attributes;
    int output_count;
    MOJOSHADER_attribute *outputs;
    int swizzle_count;
    MOJOSHADER_swizzle *swizzles;
    int symbol_count;
    MOJOSHADER_symbol *symbols;
    MOJOSHADER_preshader *preshader;
    MOJOSHADER_malloc malloc;
    MOJOSHADER_free free;
    void *malloc_data;
} MOJOSHADER_parseData;

DECLSPEC const MOJOSHADER_parseData *MOJOSHADER_parse(
    const char *profile, const char *mainfn, const unsigned char *tokenbuf, const unsigned bufsize,
    const MOJOSHADER_swizzle *swiz, const unsigned swizcount,
    const MOJOSHADER_samplerMap *smap, const unsigned smapcount,
    MOJOSHADER_malloc m, MOJOSHADER_free f, void *d);
DECLSPEC const MOJOSHADER_preshader *MOJOSHADER_parsePreshader(
    const unsigned char *buf, const unsigned len, MOJOSHADER_malloc m, MOJOSHADER_free f, void *d);
DECLSPEC void MOJOSHADER_freePreshader(const MOJOSHADER_preshader *),
              MOJOSHADER_freeParseData(const MOJOSHADER_parseData *);

typedef enum {
    MOJOSHADER_VERTEXELEMENTFORMAT_SINGLE, MOJOSHADER_VERTEXELEMENTFORMAT_VECTOR2,
    MOJOSHADER_VERTEXELEMENTFORMAT_VECTOR3, MOJOSHADER_VERTEXELEMENTFORMAT_VECTOR4,
    MOJOSHADER_VERTEXELEMENTFORMAT_COLOR, MOJOSHADER_VERTEXELEMENTFORMAT_BYTE4,
    MOJOSHADER_VERTEXELEMENTFORMAT_SHORT2, MOJOSHADER_VERTEXELEMENTFORMAT_SHORT4,
    MOJOSHADER_VERTEXELEMENTFORMAT_NORMALIZEDSHORT2, MOJOSHADER_VERTEXELEMENTFORMAT_NORMALIZEDSHORT4,
    MOJOSHADER_VERTEXELEMENTFORMAT_HALFVECTOR2, MOJOSHADER_VERTEXELEMENTFORMAT_HALFVECTOR4
} MOJOSHADER_vertexElementFormat;

typedef struct MOJOSHADER_vertexAttribute {
    MOJOSHADER_usage usage;
    MOJOSHADER_vertexElementFormat vertexElementFormat;
    int usageIndex;
} MOJOSHADER_vertexAttribute;

DECLSPEC int MOJOSHADER_linkSPIRVShaders(
    const MOJOSHADER_parseData *vertex_spirv, const MOJOSHADER_parseData *pixel_spirv,
    const MOJOSHADER_vertexAttribute *vertexAttributes, const int vertexAttributeCount);

typedef enum {
    MOJOSHADER_ATTRIBUTE_UNKNOWN = -1, MOJOSHADER_ATTRIBUTE_BYTE, MOJOSHADER_ATTRIBUTE_UBYTE,
    MOJOSHADER_ATTRIBUTE_SHORT, MOJOSHADER_ATTRIBUTE_USHORT, MOJOSHADER_ATTRIBUTE_INT,
    MOJOSHADER_ATTRIBUTE_UINT, MOJOSHADER_ATTRIBUTE_FLOAT, MOJOSHADER_ATTRIBUTE_DOUBLE,
    MOJOSHADER_ATTRIBUTE_HALF_FLOAT
} MOJOSHADER_attributeType;

#define IW4_MOJO_HANDLE(T) typedef struct T T
IW4_MOJO_HANDLE(MOJOSHADER_glContext);
IW4_MOJO_HANDLE(MOJOSHADER_d3d11Context);
IW4_MOJO_HANDLE(MOJOSHADER_sdlContext);
IW4_MOJO_HANDLE(MOJOSHADER_glShader);
IW4_MOJO_HANDLE(MOJOSHADER_d3d11Shader);
IW4_MOJO_HANDLE(MOJOSHADER_sdlShaderData);
IW4_MOJO_HANDLE(MOJOSHADER_glProgram);
IW4_MOJO_HANDLE(MOJOSHADER_sdlProgram);
#ifndef SDL_GPU_H
IW4_MOJO_HANDLE(SDL_GPUShader);
IW4_MOJO_HANDLE(SDL_GPUCommandBuffer);
IW4_MOJO_HANDLE(SDL_GPUDevice);
#endif
#undef IW4_MOJO_HANDLE

#define IW4_MOJO_BUFFERS float **, int **, unsigned char **, float **, int **, unsigned char **
#define IW4_MOJO_INPUTS const unsigned char *, const unsigned, const MOJOSHADER_swizzle *, \
                    const unsigned, const MOJOSHADER_samplerMap *, const unsigned
#define IW4_MOJO_ALLOC MOJOSHADER_malloc, MOJOSHADER_free, void *

typedef void *(MOJOSHADERCALL *MOJOSHADER_glGetProcAddress)(const char *, void *);

DECLSPEC int MOJOSHADER_glAvailableProfiles(MOJOSHADER_glGetProcAddress, void *, const char **,
                                           const int, IW4_MOJO_ALLOC);
DECLSPEC const char *MOJOSHADER_glBestProfile(MOJOSHADER_glGetProcAddress, void *, IW4_MOJO_ALLOC);
DECLSPEC unsigned MOJOSHADER_sdlGetShaderFormats(void);
DECLSPEC MOJOSHADER_glContext *MOJOSHADER_glCreateContext(
    const char *, MOJOSHADER_glGetProcAddress, void *, IW4_MOJO_ALLOC);
DECLSPEC MOJOSHADER_sdlContext *MOJOSHADER_sdlCreateContext(SDL_GPUDevice *, IW4_MOJO_ALLOC);
DECLSPEC MOJOSHADER_d3d11Context *MOJOSHADER_d3d11CreateContext(void *, void *, IW4_MOJO_ALLOC);
#undef IW4_MOJO_ALLOC

DECLSPEC void
    MOJOSHADER_glMakeContextCurrent(MOJOSHADER_glContext *),
    MOJOSHADER_glDestroyContext(MOJOSHADER_glContext *),
    MOJOSHADER_d3d11DestroyContext(MOJOSHADER_d3d11Context *),
    MOJOSHADER_sdlDestroyContext(MOJOSHADER_sdlContext *);
DECLSPEC const char
    *MOJOSHADER_glGetError(void), *MOJOSHADER_d3d11GetError(MOJOSHADER_d3d11Context *),
    *MOJOSHADER_sdlGetError(MOJOSHADER_sdlContext *);

DECLSPEC MOJOSHADER_glShader *MOJOSHADER_glCompileShader(IW4_MOJO_INPUTS);
DECLSPEC MOJOSHADER_d3d11Shader *MOJOSHADER_d3d11CompileShader(
    MOJOSHADER_d3d11Context *, const char *, IW4_MOJO_INPUTS);
DECLSPEC MOJOSHADER_sdlShaderData *MOJOSHADER_sdlCompileShader(
    MOJOSHADER_sdlContext *, const char *, IW4_MOJO_INPUTS);
DECLSPEC const MOJOSHADER_parseData
    *MOJOSHADER_glGetShaderParseData(MOJOSHADER_glShader *),
    *MOJOSHADER_d3d11GetShaderParseData(MOJOSHADER_d3d11Shader *),
    *MOJOSHADER_sdlGetShaderParseData(MOJOSHADER_sdlShaderData *);
DECLSPEC void
    MOJOSHADER_glShaderAddRef(MOJOSHADER_glShader *),
    MOJOSHADER_sdlShaderAddRef(MOJOSHADER_sdlShaderData *),
    MOJOSHADER_d3d11ShaderAddRef(MOJOSHADER_d3d11Shader *),
    MOJOSHADER_glDeleteShader(MOJOSHADER_glShader *),
    MOJOSHADER_sdlDeleteShader(MOJOSHADER_sdlContext *, MOJOSHADER_sdlShaderData *),
    MOJOSHADER_d3d11DeleteShader(MOJOSHADER_d3d11Context *, MOJOSHADER_d3d11Shader *),
    MOJOSHADER_glBindShaders(MOJOSHADER_glShader *, MOJOSHADER_glShader *),
    MOJOSHADER_glGetBoundShaders(MOJOSHADER_glShader **, MOJOSHADER_glShader **),
    MOJOSHADER_d3d11BindShaders(MOJOSHADER_d3d11Context *, MOJOSHADER_d3d11Shader *, MOJOSHADER_d3d11Shader *),
    MOJOSHADER_d3d11GetBoundShaders(MOJOSHADER_d3d11Context *, MOJOSHADER_d3d11Shader **, MOJOSHADER_d3d11Shader **),
    MOJOSHADER_sdlBindShaders(MOJOSHADER_sdlContext *, MOJOSHADER_sdlShaderData *, MOJOSHADER_sdlShaderData *),
    MOJOSHADER_sdlGetBoundShaderData(MOJOSHADER_sdlContext *, MOJOSHADER_sdlShaderData **, MOJOSHADER_sdlShaderData **),
    MOJOSHADER_sdlGetShaders(MOJOSHADER_sdlContext *, SDL_GPUShader **, SDL_GPUShader **);

DECLSPEC MOJOSHADER_glProgram *MOJOSHADER_glLinkProgram(MOJOSHADER_glShader *, MOJOSHADER_glShader *);
DECLSPEC MOJOSHADER_sdlProgram *MOJOSHADER_sdlLinkProgram(MOJOSHADER_sdlContext *, MOJOSHADER_vertexAttribute *, int);
DECLSPEC void
    MOJOSHADER_glBindProgram(MOJOSHADER_glProgram *),
    MOJOSHADER_glDeleteProgram(MOJOSHADER_glProgram *),
    MOJOSHADER_sdlBindProgram(MOJOSHADER_sdlContext *, MOJOSHADER_sdlProgram *),
    MOJOSHADER_sdlDeleteProgram(MOJOSHADER_sdlContext *, MOJOSHADER_sdlProgram *),
    MOJOSHADER_glProgramReady(void),
    MOJOSHADER_glProgramViewportInfo(int, int, int, int, int),
    MOJOSHADER_glSetLegacyBumpMapEnv(unsigned, float, float, float, float, float, float),
    MOJOSHADER_glSetVertexAttribute(MOJOSHADER_usage, int, unsigned, MOJOSHADER_attributeType,
                                    int, unsigned, const void *),
    MOJOSHADER_glSetVertexAttribDivisor(MOJOSHADER_usage, int, unsigned);
DECLSPEC int
    MOJOSHADER_glGetVertexAttribLocation(MOJOSHADER_usage, int),
    MOJOSHADER_sdlGetVertexAttribLocation(MOJOSHADER_sdlShaderData *, MOJOSHADER_usage, int),
    MOJOSHADER_d3d11GetVertexAttribLocation(MOJOSHADER_d3d11Shader *, MOJOSHADER_usage, int),
    MOJOSHADER_d3d11CompileVertexShader(MOJOSHADER_d3d11Context *, unsigned long long, void *, int, void **, int *),
    MOJOSHADER_d3d11ProgramReady(MOJOSHADER_d3d11Context *, unsigned long long);

#define IW4_MOJO_UNIFORMS(kind, type) \
    DECLSPEC void MOJOSHADER_glSetVertexShaderUniform##kind(unsigned, const type *, unsigned), \
                  MOJOSHADER_glSetPixelShaderUniform##kind(unsigned, const type *, unsigned), \
                  MOJOSHADER_glGetVertexShaderUniform##kind(unsigned, type *, unsigned), \
                  MOJOSHADER_glGetPixelShaderUniform##kind(unsigned, type *, unsigned)
IW4_MOJO_UNIFORMS(F, float);
IW4_MOJO_UNIFORMS(I, int);
IW4_MOJO_UNIFORMS(B, int);
#undef IW4_MOJO_UNIFORMS

DECLSPEC unsigned MOJOSHADER_sdlGetSamplerSlots(MOJOSHADER_sdlShaderData *);
DECLSPEC int MOJOSHADER_glMaxUniforms(MOJOSHADER_shaderType),
             MOJOSHADER_sdlGetUniformBufferSize(MOJOSHADER_sdlShaderData *);
DECLSPEC void
    MOJOSHADER_glMapUniformBufferMemory(IW4_MOJO_BUFFERS),
    MOJOSHADER_glUnmapUniformBufferMemory(),
    MOJOSHADER_sdlMapUniformBufferMemory(MOJOSHADER_sdlContext *, IW4_MOJO_BUFFERS),
    MOJOSHADER_sdlUnmapUniformBufferMemory(MOJOSHADER_sdlContext *),
    MOJOSHADER_sdlUpdateUniformBuffers(MOJOSHADER_sdlContext *, SDL_GPUCommandBuffer *),
    MOJOSHADER_d3d11MapUniformBufferMemory(MOJOSHADER_d3d11Context *, IW4_MOJO_BUFFERS),
    MOJOSHADER_d3d11UnmapUniformBufferMemory(MOJOSHADER_d3d11Context *);

#ifdef MOJOSHADER_EFFECT_SUPPORT

typedef enum MOJOSHADER_renderStateType {
    MOJOSHADER_RS_ZENABLE, MOJOSHADER_RS_FILLMODE, MOJOSHADER_RS_SHADEMODE,
    MOJOSHADER_RS_ZWRITEENABLE, MOJOSHADER_RS_ALPHATESTENABLE, MOJOSHADER_RS_LASTPIXEL,
    MOJOSHADER_RS_SRCBLEND, MOJOSHADER_RS_DESTBLEND, MOJOSHADER_RS_CULLMODE,
    MOJOSHADER_RS_ZFUNC, MOJOSHADER_RS_ALPHAREF, MOJOSHADER_RS_ALPHAFUNC,
    MOJOSHADER_RS_DITHERENABLE, MOJOSHADER_RS_ALPHABLENDENABLE, MOJOSHADER_RS_FOGENABLE,
    MOJOSHADER_RS_SPECULARENABLE, MOJOSHADER_RS_FOGCOLOR, MOJOSHADER_RS_FOGTABLEMODE,
    MOJOSHADER_RS_FOGSTART, MOJOSHADER_RS_FOGEND, MOJOSHADER_RS_FOGDENSITY,
    MOJOSHADER_RS_RANGEFOGENABLE, MOJOSHADER_RS_STENCILENABLE, MOJOSHADER_RS_STENCILFAIL,
    MOJOSHADER_RS_STENCILZFAIL, MOJOSHADER_RS_STENCILPASS, MOJOSHADER_RS_STENCILFUNC,
    MOJOSHADER_RS_STENCILREF, MOJOSHADER_RS_STENCILMASK, MOJOSHADER_RS_STENCILWRITEMASK,
    MOJOSHADER_RS_TEXTUREFACTOR, MOJOSHADER_RS_WRAP0, MOJOSHADER_RS_WRAP1, MOJOSHADER_RS_WRAP2,
    MOJOSHADER_RS_WRAP3, MOJOSHADER_RS_WRAP4, MOJOSHADER_RS_WRAP5, MOJOSHADER_RS_WRAP6,
    MOJOSHADER_RS_WRAP7, MOJOSHADER_RS_WRAP8, MOJOSHADER_RS_WRAP9, MOJOSHADER_RS_WRAP10,
    MOJOSHADER_RS_WRAP11, MOJOSHADER_RS_WRAP12, MOJOSHADER_RS_WRAP13, MOJOSHADER_RS_WRAP14,
    MOJOSHADER_RS_WRAP15, MOJOSHADER_RS_CLIPPING, MOJOSHADER_RS_LIGHTING, MOJOSHADER_RS_AMBIENT,
    MOJOSHADER_RS_FOGVERTEXMODE, MOJOSHADER_RS_COLORVERTEX, MOJOSHADER_RS_LOCALVIEWER,
    MOJOSHADER_RS_NORMALIZENORMALS, MOJOSHADER_RS_DIFFUSEMATERIALSOURCE,
    MOJOSHADER_RS_SPECULARMATERIALSOURCE, MOJOSHADER_RS_AMBIENTMATERIALSOURCE,
    MOJOSHADER_RS_EMISSIVEMATERIALSOURCE, MOJOSHADER_RS_VERTEXBLEND, MOJOSHADER_RS_CLIPPLANEENABLE,
    MOJOSHADER_RS_POINTSIZE, MOJOSHADER_RS_POINTSIZE_MIN, MOJOSHADER_RS_POINTSPRITEENABLE,
    MOJOSHADER_RS_POINTSCALEENABLE, MOJOSHADER_RS_POINTSCALE_A, MOJOSHADER_RS_POINTSCALE_B,
    MOJOSHADER_RS_POINTSCALE_C, MOJOSHADER_RS_MULTISAMPLEANTIALIAS, MOJOSHADER_RS_MULTISAMPLEMASK,
    MOJOSHADER_RS_PATCHEDGESTYLE, MOJOSHADER_RS_DEBUGMONITORTOKEN, MOJOSHADER_RS_POINTSIZE_MAX,
    MOJOSHADER_RS_INDEXEDVERTEXBLENDENABLE, MOJOSHADER_RS_COLORWRITEENABLE, MOJOSHADER_RS_TWEENFACTOR,
    MOJOSHADER_RS_BLENDOP, MOJOSHADER_RS_POSITIONDEGREE, MOJOSHADER_RS_NORMALDEGREE,
    MOJOSHADER_RS_SCISSORTESTENABLE, MOJOSHADER_RS_SLOPESCALEDEPTHBIAS,
    MOJOSHADER_RS_ANTIALIASEDLINEENABLE, MOJOSHADER_RS_MINTESSELLATIONLEVEL,
    MOJOSHADER_RS_MAXTESSELLATIONLEVEL, MOJOSHADER_RS_ADAPTIVETESS_X, MOJOSHADER_RS_ADAPTIVETESS_Y,
    MOJOSHADER_RS_ADAPTIVETESS_Z, MOJOSHADER_RS_ADAPTIVETESS_W, MOJOSHADER_RS_ENABLEADAPTIVETESSELLATION,
    MOJOSHADER_RS_TWOSIDEDSTENCILMODE, MOJOSHADER_RS_CCW_STENCILFAIL, MOJOSHADER_RS_CCW_STENCILZFAIL,
    MOJOSHADER_RS_CCW_STENCILPASS, MOJOSHADER_RS_CCW_STENCILFUNC, MOJOSHADER_RS_COLORWRITEENABLE1,
    MOJOSHADER_RS_COLORWRITEENABLE2, MOJOSHADER_RS_COLORWRITEENABLE3, MOJOSHADER_RS_BLENDFACTOR,
    MOJOSHADER_RS_SRGBWRITEENABLE, MOJOSHADER_RS_DEPTHBIAS, MOJOSHADER_RS_SEPARATEALPHABLENDENABLE,
    MOJOSHADER_RS_SRCBLENDALPHA, MOJOSHADER_RS_DESTBLENDALPHA, MOJOSHADER_RS_BLENDOPALPHA,
    MOJOSHADER_RS_VERTEXSHADER = 146, MOJOSHADER_RS_PIXELSHADER
} MOJOSHADER_renderStateType;

typedef enum MOJOSHADER_samplerStateType {
    MOJOSHADER_SAMP_UNKNOWN0, MOJOSHADER_SAMP_UNKNOWN1, MOJOSHADER_SAMP_UNKNOWN2, MOJOSHADER_SAMP_UNKNOWN3,
    MOJOSHADER_SAMP_TEXTURE, MOJOSHADER_SAMP_ADDRESSU, MOJOSHADER_SAMP_ADDRESSV, MOJOSHADER_SAMP_ADDRESSW,
    MOJOSHADER_SAMP_BORDERCOLOR, MOJOSHADER_SAMP_MAGFILTER, MOJOSHADER_SAMP_MINFILTER, MOJOSHADER_SAMP_MIPFILTER,
    MOJOSHADER_SAMP_MIPMAPLODBIAS, MOJOSHADER_SAMP_MAXMIPLEVEL, MOJOSHADER_SAMP_MAXANISOTROPY,
    MOJOSHADER_SAMP_SRGBTEXTURE, MOJOSHADER_SAMP_ELEMENTINDEX, MOJOSHADER_SAMP_DMAPOFFSET
} MOJOSHADER_samplerStateType;

typedef enum MOJOSHADER_textureAddress {
    MOJOSHADER_TADDRESS_WRAP = 1, MOJOSHADER_TADDRESS_MIRROR, MOJOSHADER_TADDRESS_CLAMP,
    MOJOSHADER_TADDRESS_BORDER, MOJOSHADER_TADDRESS_MIRRORONCE
} MOJOSHADER_textureAddress;

typedef enum MOJOSHADER_textureFilterType {
    MOJOSHADER_TEXTUREFILTER_NONE, MOJOSHADER_TEXTUREFILTER_POINT, MOJOSHADER_TEXTUREFILTER_LINEAR,
    MOJOSHADER_TEXTUREFILTER_ANISOTROPIC, MOJOSHADER_TEXTUREFILTER_PYRAMIDALQUAD,
    MOJOSHADER_TEXTUREFILTER_GAUSSIANQUAD, MOJOSHADER_TEXTUREFILTER_CONVOLUTIONMONO
} MOJOSHADER_textureFilterType;

typedef enum MOJOSHADER_blendMode {
    MOJOSHADER_BLEND_ZERO = 1, MOJOSHADER_BLEND_ONE, MOJOSHADER_BLEND_SRCCOLOR,
    MOJOSHADER_BLEND_INVSRCCOLOR, MOJOSHADER_BLEND_SRCALPHA, MOJOSHADER_BLEND_INVSRCALPHA,
    MOJOSHADER_BLEND_DESTALPHA, MOJOSHADER_BLEND_INVDESTALPHA, MOJOSHADER_BLEND_DESTCOLOR,
    MOJOSHADER_BLEND_INVDESTCOLOR, MOJOSHADER_BLEND_SRCALPHASAT, MOJOSHADER_BLEND_BOTHSRCALPHA,
    MOJOSHADER_BLEND_BOTHINVSRCALPHA, MOJOSHADER_BLEND_BLENDFACTOR, MOJOSHADER_BLEND_INVBLENDFACTOR,
    MOJOSHADER_BLEND_SRCCOLOR2, MOJOSHADER_BLEND_INVSRCCOLOR2
} MOJOSHADER_blendMode;

typedef enum MOJOSHADER_blendOp {
    MOJOSHADER_BLENDOP_ADD = 1, MOJOSHADER_BLENDOP_SUBTRACT, MOJOSHADER_BLENDOP_REVSUBTRACT,
    MOJOSHADER_BLENDOP_MIN, MOJOSHADER_BLENDOP_MAX
} MOJOSHADER_blendOp;

typedef enum MOJOSHADER_vertexBlendFlags {
    MOJOSHADER_VBF_DISABLE, MOJOSHADER_VBF_1WEIGHTS, MOJOSHADER_VBF_2WEIGHTS,
    MOJOSHADER_VBF_3WEIGHTS, MOJOSHADER_VBF_TWEENING = 255, MOJOSHADER_VBF_0WEIGHTS
} MOJOSHADER_vertexBlendFlags;

typedef enum MOJOSHADER_stencilOp {
    MOJOSHADER_STENCILOP_KEEP = 1, MOJOSHADER_STENCILOP_ZERO, MOJOSHADER_STENCILOP_REPLACE,
    MOJOSHADER_STENCILOP_INCRSAT, MOJOSHADER_STENCILOP_DECRSAT, MOJOSHADER_STENCILOP_INVERT,
    MOJOSHADER_STENCILOP_INCR, MOJOSHADER_STENCILOP_DECR
} MOJOSHADER_stencilOp;

typedef enum MOJOSHADER_compareFunc {
    MOJOSHADER_CMP_NEVER = 1, MOJOSHADER_CMP_LESS, MOJOSHADER_CMP_EQUAL, MOJOSHADER_CMP_LESSEQUAL,
    MOJOSHADER_CMP_GREATER, MOJOSHADER_CMP_NOTEQUAL, MOJOSHADER_CMP_GREATEREQUAL, MOJOSHADER_CMP_ALWAYS
} MOJOSHADER_compareFunc;

typedef enum MOJOSHADER_cullMode {
    MOJOSHADER_CULL_NONE = 1, MOJOSHADER_CULL_CW, MOJOSHADER_CULL_CCW
} MOJOSHADER_cullMode;
typedef enum MOJOSHADER_zBufferType {
    MOJOSHADER_ZB_FALSE, MOJOSHADER_ZB_TRUE, MOJOSHADER_ZB_USEW
} MOJOSHADER_zBufferType;
typedef enum MOJOSHADER_fogMode {
    MOJOSHADER_FOG_NONE, MOJOSHADER_FOG_EXP, MOJOSHADER_FOG_EXP2, MOJOSHADER_FOG_LINEAR
} MOJOSHADER_fogMode;
typedef enum MOJOSHADER_materialColorSource {
    MOJOSHADER_MCS_MATERIAL, MOJOSHADER_MCS_COLOR1, MOJOSHADER_MCS_COLOR2
} MOJOSHADER_materialColorSource;
typedef enum MOJOSHADER_shadeMode {
    MOJOSHADER_SHADE_FLAT = 1, MOJOSHADER_SHADE_GOURAUD, MOJOSHADER_SHADE_PHONG
} MOJOSHADER_shadeMode;
typedef enum MOJOSHADER_fillMode {
    MOJOSHADER_FILL_POINT = 1, MOJOSHADER_FILL_WIREFRAME, MOJOSHADER_FILL_SOLID
} MOJOSHADER_fillMode;
typedef enum MOJOSHADER_patchedEdgeStyle {
    MOJOSHADER_PATCHEDGE_DISCRETE, MOJOSHADER_PATCHEDGE_CONTINUOUS
} MOJOSHADER_patchedEdgeStyle;
typedef enum MOJOSHADER_degreeType {
    MOJOSHADER_DEGREE_LINEAR = 1, MOJOSHADER_DEGREE_QUADRATIC,
    MOJOSHADER_DEGREE_CUBIC, MOJOSHADER_DEGREE_QUINTIC = 5
} MOJOSHADER_degreeType;
typedef enum MOJOSHADER_debugMonitorTokens {
    MOJOSHADER_DMT_ENABLE, MOJOSHADER_DMT_DISABLE
} MOJOSHADER_debugMonitorTokens;

typedef struct MOJOSHADER_effectValue {
    const char *name, *semantic;
    MOJOSHADER_symbolTypeInfo type;
    unsigned value_count;
    MOJOSHADERNAMELESS union {
        void *values; int *valuesI; float *valuesF;
        MOJOSHADER_zBufferType *valuesZBT;
        MOJOSHADER_fillMode *valuesFiM;
        MOJOSHADER_shadeMode *valuesSM;
        MOJOSHADER_blendMode *valuesBM;
        MOJOSHADER_cullMode *valuesCM;
        MOJOSHADER_compareFunc *valuesCF;
        MOJOSHADER_fogMode *valuesFoM;
        MOJOSHADER_stencilOp *valuesSO;
        MOJOSHADER_materialColorSource *valuesMCS;
        MOJOSHADER_vertexBlendFlags *valuesVBF;
        MOJOSHADER_patchedEdgeStyle *valuesPES;
        MOJOSHADER_debugMonitorTokens *valuesDMT;
        MOJOSHADER_blendOp *valuesBO;
        MOJOSHADER_degreeType *valuesDT;
        MOJOSHADER_textureAddress *valuesTA;
        MOJOSHADER_textureFilterType *valuesTFT;
        struct MOJOSHADER_effectSamplerState *valuesSS;
    };
} MOJOSHADER_effectValue, MOJOSHADER_effectAnnotation;

typedef struct MOJOSHADER_effectSamplerState {
    MOJOSHADER_samplerStateType type;
    MOJOSHADER_effectValue value;
} MOJOSHADER_effectSamplerState;

typedef struct MOJOSHADER_samplerStateRegister {
    const char *sampler_name;
    unsigned sampler_register, sampler_state_count;
    const MOJOSHADER_effectSamplerState *sampler_states;
} MOJOSHADER_samplerStateRegister;

typedef struct MOJOSHADER_effectState {
    MOJOSHADER_renderStateType type;
    MOJOSHADER_effectValue value;
} MOJOSHADER_effectState;

typedef struct MOJOSHADER_effectStateChanges {
    unsigned render_state_change_count;
    const MOJOSHADER_effectState *render_state_changes;
    unsigned sampler_state_change_count;
    const MOJOSHADER_samplerStateRegister *sampler_state_changes;
    unsigned vertex_sampler_state_change_count;
    const MOJOSHADER_samplerStateRegister *vertex_sampler_state_changes;
} MOJOSHADER_effectStateChanges;

typedef struct MOJOSHADER_effectShader {
    MOJOSHADER_symbolType type;
    unsigned technique, pass, is_preshader;
    unsigned preshader_param_count, *preshader_params, param_count, *params;
    unsigned sampler_count;
    MOJOSHADER_samplerStateRegister *samplers;
    MOJOSHADERNAMELESS union { void *shader; const MOJOSHADER_preshader *preshader; };
} MOJOSHADER_effectShader;

typedef struct MOJOSHADER_effectString {
    MOJOSHADER_symbolType type;
    const char *string;
} MOJOSHADER_effectString;

typedef struct MOJOSHADER_effectSamplerMap {
    MOJOSHADER_symbolType type;
    const char *name;
} MOJOSHADER_effectSamplerMap;

typedef struct MOJOSHADER_effectTexture { MOJOSHADER_symbolType type; } MOJOSHADER_effectTexture;

typedef union MOJOSHADER_effectObject {
    MOJOSHADER_symbolType type;
    MOJOSHADERNAMELESS union {
        MOJOSHADER_effectShader shader;
        MOJOSHADER_effectSamplerMap mapping;
        MOJOSHADER_effectString string;
        MOJOSHADER_effectTexture texture;
    };
} MOJOSHADER_effectObject;

typedef struct MOJOSHADER_effectParam {
    MOJOSHADER_effectValue value;
    unsigned annotation_count;
    MOJOSHADER_effectAnnotation *annotations;
} MOJOSHADER_effectParam;

typedef struct MOJOSHADER_effectPass {
    const char *name;
    unsigned state_count;
    MOJOSHADER_effectState *states;
    unsigned annotation_count;
    MOJOSHADER_effectAnnotation *annotations;
} MOJOSHADER_effectPass;

typedef struct MOJOSHADER_effectTechnique {
    const char *name;
    unsigned pass_count;
    MOJOSHADER_effectPass *passes;
    unsigned annotation_count;
    MOJOSHADER_effectAnnotation *annotations;
} MOJOSHADER_effectTechnique;

typedef const char *(MOJOSHADERCALL *MOJOSHADER_getErrorFunc)(const void *);
typedef MOJOSHADER_parseData *(MOJOSHADERCALL *MOJOSHADER_getParseDataFunc)(void *);
typedef void *(MOJOSHADERCALL *MOJOSHADER_compileShaderFunc)(const void *, const char *, IW4_MOJO_INPUTS);
typedef void (MOJOSHADERCALL *MOJOSHADER_mapUniformBufferMemoryFunc)(const void *, IW4_MOJO_BUFFERS),
             (MOJOSHADERCALL *MOJOSHADER_unmapUniformBufferMemoryFunc)(const void *),
             (MOJOSHADERCALL *MOJOSHADER_shaderAddRefFunc)(void *),
             (MOJOSHADERCALL *MOJOSHADER_deleteShaderFunc)(const void *, void *),
             (MOJOSHADERCALL *MOJOSHADER_bindShadersFunc)(const void *, void *, void *),
             (MOJOSHADERCALL *MOJOSHADER_getBoundShadersFunc)(const void *, void **, void **);

typedef struct MOJOSHADER_effectShaderContext {
    MOJOSHADER_compileShaderFunc compileShader;
    MOJOSHADER_shaderAddRefFunc shaderAddRef;
    MOJOSHADER_deleteShaderFunc deleteShader;
    MOJOSHADER_getParseDataFunc getParseData;
    MOJOSHADER_bindShadersFunc bindShaders;
    MOJOSHADER_getBoundShadersFunc getBoundShaders;
    MOJOSHADER_mapUniformBufferMemoryFunc mapUniformBufferMemory;
    MOJOSHADER_unmapUniformBufferMemoryFunc unmapUniformBufferMemory;
    MOJOSHADER_getErrorFunc getError;
    const void *shaderContext;
    MOJOSHADER_malloc m;
    MOJOSHADER_free f;
    void *malloc_data;
} MOJOSHADER_effectShaderContext;

typedef struct MOJOSHADER_effect {
    int error_count;
    MOJOSHADER_error *errors;
    int param_count;
    MOJOSHADER_effectParam *params;
    int technique_count;
    MOJOSHADER_effectTechnique *techniques;
    int object_count;
    MOJOSHADER_effectObject *objects;
    const MOJOSHADER_effectTechnique *current_technique;
    int current_pass, restore_shader_state;
    MOJOSHADER_effectStateChanges *state_changes;
    MOJOSHADER_effectShader *current_vert_raw, *current_pixl_raw;
    void *current_vert, *current_pixl, *prev_vertex_shader, *prev_pixel_shader;
    MOJOSHADER_effectShaderContext ctx;
} MOJOSHADER_effect;

DECLSPEC MOJOSHADER_effect
    *MOJOSHADER_compileEffect(IW4_MOJO_INPUTS, const MOJOSHADER_effectShaderContext *),
    *MOJOSHADER_cloneEffect(const MOJOSHADER_effect *);
DECLSPEC const MOJOSHADER_effectTechnique
    *MOJOSHADER_effectGetCurrentTechnique(const MOJOSHADER_effect *),
    *MOJOSHADER_effectFindNextValidTechnique(const MOJOSHADER_effect *, const MOJOSHADER_effectTechnique *);
DECLSPEC void
    MOJOSHADER_effectBegin(MOJOSHADER_effect *, unsigned *, int, MOJOSHADER_effectStateChanges *),
    MOJOSHADER_effectBeginPass(MOJOSHADER_effect *, unsigned),
    MOJOSHADER_effectCommitChanges(MOJOSHADER_effect *),
    MOJOSHADER_effectEndPass(MOJOSHADER_effect *),
    MOJOSHADER_effectEnd(MOJOSHADER_effect *),
    MOJOSHADER_effectSetTechnique(MOJOSHADER_effect *, const MOJOSHADER_effectTechnique *),
    MOJOSHADER_effectSetRawValueName(const MOJOSHADER_effect *, const char *, const void *, const unsigned, const unsigned),
    MOJOSHADER_effectSetRawValueHandle(const MOJOSHADER_effectParam *, const void *, const unsigned, const unsigned),
    MOJOSHADER_deleteEffect(const MOJOSHADER_effect *);
DECLSPEC void *MOJOSHADER_mtlCompileLibrary(MOJOSHADER_effect *), MOJOSHADER_mtlDeleteLibrary(void *);

#endif

#undef IW4_MOJO_INPUTS
#undef IW4_MOJO_BUFFERS
#ifdef __cplusplus
}
#endif
#endif
