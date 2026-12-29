#pragma once
#include "photon_depth.h"  /* shared visibility and backend constants */

#ifdef __cplusplus
extern "C" {
#endif

PHOTON_DEPTH_API void* photon_matting_create(const char* model_path, int width, int height,
    int num_threads, int backend_preference, char* err_buf, int err_buf_len);
PHOTON_DEPTH_API void photon_matting_destroy(void* handle);
PHOTON_DEPTH_API void photon_matting_reset_state(void* handle);
// RGBA input and R8 output share row origin. Set flip_y for bottom-up Unity textures.
PHOTON_DEPTH_API int photon_matting_infer_rgba8(void* handle, const uint8_t* rgba,
    int stride_bytes, int flip_y, uint8_t* out_alpha_r8, float* out_infer_ms, int* out_scene_cut);
PHOTON_DEPTH_API const char* photon_matting_backend_name(void* handle);

#ifdef __cplusplus
}
#endif
