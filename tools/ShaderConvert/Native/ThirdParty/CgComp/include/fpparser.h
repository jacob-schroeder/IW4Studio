#pragma once
#include "parser.h"

enum { NV_OPTION_FP1 = 1, NV_OPTION_FP2 = 2, NV_OPTION_FP3 = 4 };
typedef struct _oparam { std::string alias; s32 index; u8 is_fp16; } oparam;

class CFPParser : public CParser {
    std::list<oparam> m_lOParameters;
    s32 ConvertInputReg(const char *token) override;
    const char *ParseOutputMask(const char *token, u8 *mask) override;

public:
    CFPParser();
    ~CFPParser() override;
    int Parse(const char *str) override;
};
