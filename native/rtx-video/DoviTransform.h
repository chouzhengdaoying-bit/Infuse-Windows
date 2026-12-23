/* GPU reconstruction uses libplacebo's published reshaping/PQ equations.
 * SPDX-License-Identifier: LGPL-2.1-or-later
 * This wire layout is shared by the C filter, C++ bridge and CUDA kernel.
 * It contains values, never pointers into a decoder-owned RPU buffer. */
#pragma once
struct WfDoviComponent {
    int count;
    float pivots[9];
    int method[8];
    float poly[8][3];
    int order[8];
    float constant[8];
    float mmr[8][3][7];
};
struct WfDoviTransform {
    float offset[3], nonlinear[9], linear[9];
    struct WfDoviComponent comp[3];
    int nlq_active,el_width,el_height,el_ten;
    float nlq_offset[3],nlq_slope[3],nlq_threshold[3];
};
