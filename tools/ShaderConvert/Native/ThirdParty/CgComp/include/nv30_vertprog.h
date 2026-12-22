#pragma once
#include "nvfx_shader.h"

enum {
    NV30_VP_INST_DEST_POS, NV30_VP_INST_DEST_BFC0, NV30_VP_INST_DEST_BFC1,
    NV30_VP_INST_DEST_COL0, NV30_VP_INST_DEST_COL1, NV30_VP_INST_DEST_FOGC,
    NV30_VP_INST_DEST_PSZ
};
constexpr int NV30_VP_INST_DEST_TC(int channel) { return channel + 8; }
constexpr int NV30_VP_INST_DEST_CLP(int plane) { return plane + 17; }
