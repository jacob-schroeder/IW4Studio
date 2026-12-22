#pragma once
#include "nv30_vertprog.h"
#include "nv40_vertprog.h"
#include "nv30-40_3d.xml.h"
#include <list>
#include <vector>
#include <sstream>
#include <stdexcept>
#include <string>

enum {
    MAX_NV_VERTEX_PROGRAM_INSTRUCTIONS = 512, MAX_NV_FRAGMENT_PROGRAM_INSTRUCTIONS = 1024,
    MAX_NV_VERTEX_PROGRAM_INPUTS = 16, MAX_NV_FRAGMENT_PROGRAM_INPUTS = 12,
    MAX_NV_VERTEX_PROGRAM_OUTPUTS = 15, MAX_NV_FRAGMENT_PROGRAM_OUTPUTS = 3,
    MAX_NV_VERTEX_PROGRAM_TEMPS = 16, MAX_NV_FRAGMENT_PROGRAM_TEMPS = 96,
    MAX_NV_VERTEX_PROGRAM_PARAMS = 96, MAX_NV_FRAGMENT_PROGRAM_PARAMS = 64,
    MAX_NV_FRAGMENT_PROGRAM_WRITE_ONLYS = 2
};

enum eparams {
    PARAM_BOOL, PARAM_BOOL1, PARAM_BOOL2, PARAM_BOOL3, PARAM_BOOL4,
    PARAM_FLOAT, PARAM_FLOAT1, PARAM_FLOAT2, PARAM_FLOAT3, PARAM_FLOAT4,
    PARAM_FLOAT3x4, PARAM_FLOAT4x4, PARAM_FLOAT3x3, PARAM_FLOAT4x3,
    PARAM_SAMPLER1D, PARAM_SAMPLER2D, PARAM_SAMPLER3D, PARAM_SAMPLERCUBE,
    PARAM_SAMPLERRECT, PARAM_SAMPLERSHADOW1D, PARAM_SAMPLERSHADOW2D,
    PARAM_SAMPLERSHADOWRECT, PARAM_NULL = 255
};

struct _param {
    std::string name;
    u8 is_const = 0, is_internal = 0, type = PARAM_NULL;
    s32 index = -1;
    f32 (*values)[4] = nullptr;
    s32 count = -1, user = -1;
};
using param = _param;

typedef struct _jmpdst { std::string ident; u32 location; } jmpdst;
typedef struct _ioset { std::string name; int index; } ioset;
typedef struct _paramtype { std::string ident; eparams type; } paramtype;
typedef struct _opcode opcode;

char *cgcomp_strtok(char *text, const char *delimiters);

class CParser {
public:
    CParser();
    virtual ~CParser();
    virtual int Parse(const char *str) = 0;
    static void InitParameter(param *p);
    std::list<param> GetParameters() const { return m_lParameters; }
    struct nvfx_insn *GetInstructions() const { return m_pInstructions; }
    int GetInstructionCount() const { return m_nInstructions; }

protected:
    struct Reader;
    int m_nOption = 0, m_nInstructions = 0;
    struct nvfx_insn *m_pInstructions = nullptr;
    std::list<jmpdst> m_lJmpDst, m_lIdent;
    std::list<param> m_lParameters;

    virtual s32 ConvertInputReg(const char *token) = 0;
    virtual const char *ParseOutputMask(const char *token, u8 *mask) = 0;
    void ParseComment(const char *line);
    void InitInstruction(struct nvfx_insn *insn, u8 op);
    s32 GetParamType(const char *param_str);
    const char *ParseTempReg(const char *token, s32 *idx);
    const char *ParseRegSwizzle(const char *token, struct nvfx_src *reg);
    const char *ConvertCond(const char *token, struct nvfx_insn *insn);
    const char *ParseCond(const char *token, struct nvfx_insn *insn);
    const char *ParseMaskedDstRegExt(const char *token, struct nvfx_insn *insn);
    void ParseTextureUnit(const char *token, s32 *texUnit);
    void ParseTextureTarget(const char *token, s32 *texTarget);
    bool isLetter(int c);
    bool isDigit(int c);
    bool isWhitespace(int c);
    const char *SkipSpaces(const char *ptr) {
        return ptr ? ptr + strspn(ptr, " ") : nullptr;
    }
};
