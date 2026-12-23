#pragma once
#include <stdint.h>
// Design contract for a future custom C++ renderer, not implemented by this header.
// Preview 0.5 plays through libmpv's FFmpeg/D3D11/DXGI composition renderer.
// A later standalone backend can implement this ABI without replacing the WinUI shell.
#ifdef _WIN32
#define LUMA_API __declspec(dllexport)
#define LUMA_CALL __cdecl
#else
#define LUMA_API
#define LUMA_CALL
#endif
#ifdef __cplusplus
extern "C" {
#endif
typedef struct luma_renderer luma_renderer;
typedef enum luma_backend { LUMA_D3D11 = 1, LUMA_D3D12 = 2 } luma_backend;
typedef struct luma_config {
    uint32_t abi_version;
    luma_backend backend;
    uint32_t pixel_width, pixel_height;
    uint32_t request_vsr, request_rtx_hdr, request_smooth_motion;
} luma_config;
typedef struct luma_frame {
    // DXGI resource pointer with explicit native refcount ownership.
    // Producer owns it until submit returns; renderer AddRefs if queued.
    void* texture;
    uint32_t subresource;
    int64_t pts_100ns;
    uint32_t color_primaries, transfer_function, matrix_coefficients;
    uint32_t full_range;
    void* shared_fence;
    uint64_t fence_value;
} luma_frame;
// HRESULT-style result; unsupported enhancements must fail explicitly.
LUMA_API int32_t LUMA_CALL luma_renderer_create(const luma_config*, luma_renderer**);
// Returns an AddRef'd IDXGISwapChain; UI calls ISwapChainPanelNative::SetSwapChain.
LUMA_API int32_t LUMA_CALL luma_renderer_get_swap_chain(luma_renderer*, void**);
LUMA_API int32_t LUMA_CALL luma_renderer_submit(luma_renderer*, const luma_frame*);
LUMA_API int32_t LUMA_CALL luma_renderer_resize(luma_renderer*, uint32_t, uint32_t);
LUMA_API void LUMA_CALL luma_renderer_destroy(luma_renderer*);
#ifdef __cplusplus
}
#endif
