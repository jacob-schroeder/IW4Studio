#pragma once
#include "parser.h"

enum { NV_OPTION_VP1 = 1, NV_OPTION_VP2 = 2, NV_OPTION_VP3 = 4 };

class CVPParser : public CParser {
    s32 ConvertInputReg(const char *token) override;
    const char *ParseOutputMask(const char *token, u8 *mask) override;

public:
    CVPParser();
    ~CVPParser() override;
    int Parse(const char *str) override;
};
