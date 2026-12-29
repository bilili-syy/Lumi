#ifndef PHOTON_DEPTH_H
#define PHOTON_DEPTH_H

#include <stdint.h>

#if defined(_WIN32) || defined(__CYGWIN__)
  #if defined(PHOTON_DEPTH_EXPORTS)
    #define PHOTON_DEPTH_API __declspec(dllexport)
  #else
    #define PHOTON_DEPTH_API __declspec(dllimport)
  #endif
#elif defined(__GNUC__) && __GNUC__ >= 4
  #define PHOTON_DEPTH_API __attribute__((visibility("default")))
#else
  #define PHOTON_DEPTH_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

enum {
    PHOTON_DEPTH_BACKEND_CPU = 0,
    PHOTON_DEPTH_BACKEND_OPENCL = 1,
    PHOTON_DEPTH_BACKEND_VULKAN = 2
};

PHOTON_DEPTH_API void* photon_depth_create(
    const char* model_path,
    int width,
    int height,
    int num_threads,
    int backend_preference,
    char* err_buf,
    int err_buf_len);

PHOTON_DEPTH_API void photon_depth_destroy(void* handle);

PHOTON_DEPTH_API void photon_depth_reset_stabilizer(void* handle);

PHOTON_DEPTH_API int photon_depth_infer_rgba8(
    void* handle,
    const uint8_t* rgba,
    int stride_bytes,
    int flip_y,
    uint8_t* out_near_r8,
    float* out_infer_ms,
    int* out_scene_cut);

PHOTON_DEPTH_API const char* photon_depth_backend_name(void* handle);

#ifdef __cplusplus
}
#endif

#endif /* PHOTON_DEPTH_H */
