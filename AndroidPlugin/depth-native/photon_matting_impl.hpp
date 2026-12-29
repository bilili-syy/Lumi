#pragma once
// Included by exactly one backend per target. Keep state, orientation and ABI identical.
#include "photon_matting.h"
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
constexpr int side = 256, pixels = side * side;
constexpr const char* inputs[] = {"src", "r1i", "r2i", "r3i", "r4i"};
constexpr const char* outputs[] = {"pha", "r1o", "r2o", "r3o", "r4o", "fgr"};
using Shape = std::array<int64_t, 4>;
constexpr Shape shapes[] = {{1,3,256,256}, {1,16,128,128}, {1,20,64,64},
                            {1,40,32,32}, {1,64,16,16}, {1,1,256,256}};
constexpr Shape shape(bool output, int i) {
    return shapes[output && i == 0 ? 5 : (i == 5 ? 0 : i)];
}

struct MatteContext {
    const char* backend = nullptr;
    std::array<float, 3 * pixels> src{};
    std::array<float, pixels> pha{};
    std::vector<float> states[2][4];
    int current = 0;
    std::array<uint8_t, pixels> luma{};
    std::array<int, 16> histogram{};
    bool history = false;

    MatteContext() {
        for (auto& bank : states) {
            for (int i = 0; i < 4; ++i) {
                auto s = shapes[i + 1];
                bank[i].resize(s[1] * s[2] * s[3]);
            }
        }
    }
    virtual ~MatteContext() = default;
    virtual bool run() = 0;
    void reset() {
        for (auto& bank : states)
            for (auto& state : bank) std::fill(state.begin(), state.end(), 0.f);
        current = 0;
        history = false;
    }
    bool prepare(const uint8_t* rgba, size_t stride, bool flip) {
        std::array<int, 16> bins{};
        int diff = 0;
        for (int y = 0; y < side; ++y) {
            const auto* row = rgba + (flip ? side - 1 - y : y) * stride;
            for (int x = 0; x < side; ++x) {
                int i = y * side + x;
                int r = row[x*4], g = row[x*4+1], b = row[x*4+2];
                src[i] = r / 255.f;
                src[i + pixels] = g / 255.f;
                src[i + 2*pixels] = b / 255.f;
                int gray = (77*r + 150*g + 29*b + 128) >> 8;
                ++bins[gray >> 4];
                diff += std::abs(gray - luma[i]);
                luma[i] = static_cast<uint8_t>(gray);
            }
        }
        int distance = 0;
        for (int i = 0; i < 16; ++i) distance += std::abs(bins[i] - histogram[i]);
        histogram = bins;
        // Require a histogram change for moderate motion. Large MAD catches hard cuts.
        return history && (diff > pixels*70 || (diff > pixels*32 && distance > pixels*0.45f));
    }
};
std::unique_ptr<MatteContext> create_backend(const char* path, int threads, int preference);
} // namespace

extern "C" {
PHOTON_DEPTH_API void* photon_matting_create(const char* path, int width, int height,
    int threads, int preference, char* error, int length) {
    try {
        if (error && length > 0) *error = 0;
        if (!path || !*path || width != side || height != side)
            throw std::invalid_argument("RVM requires a model path and 256x256 input");
        return create_backend(path, threads <= 0 ? 2 : std::min(threads, 4), preference).release();
    } catch (const std::exception& ex) {
        if (error && length > 0) std::snprintf(error, length, "%s", ex.what());
        return nullptr;
    } catch (...) {
        if (error && length > 0) std::snprintf(error, length, "RVM initialization failed");
        return nullptr;
    }
}
PHOTON_DEPTH_API void photon_matting_destroy(void* handle) {
    try { delete static_cast<MatteContext*>(handle); } catch (...) {}
}
PHOTON_DEPTH_API void photon_matting_reset_state(void* handle) {
    try { if (handle) static_cast<MatteContext*>(handle)->reset(); } catch (...) {}
}
PHOTON_DEPTH_API const char* photon_matting_backend_name(void* handle) {
    try { return handle ? static_cast<MatteContext*>(handle)->backend : "invalid"; }
    catch (...) { return "error"; }
}
PHOTON_DEPTH_API int photon_matting_infer_rgba8(void* handle, const uint8_t* rgba,
    int stride, int flip, uint8_t* alpha, float* ms, int* scene_cut) {
    try {
        if (ms) *ms = 0;
        if (scene_cut) *scene_cut = 0;
        if (!handle || !rgba || !alpha) return -1;
        if (!stride) stride = side * 4;
        if (stride < side * 4) return -2;
        auto start = std::chrono::steady_clock::now();
        auto& ctx = *static_cast<MatteContext*>(handle);
        if (ctx.prepare(rgba, stride, flip != 0)) {
            ctx.reset();
            if (scene_cut) *scene_cut = 1;
        }
        if (!ctx.run()) { ctx.reset(); return -3; }
        for (int y = 0; y < side; ++y) {
            auto* row = alpha + (flip ? side - 1 - y : y) * side;
            for (int x = 0; x < side; ++x) {
                float a = ctx.pha[y * side + x];
                if (!std::isfinite(a)) { ctx.reset(); return -4; }
                row[x] = static_cast<uint8_t>(std::clamp(a, 0.f, 1.f) * 255.f + 0.5f);
            }
        }
        ctx.current ^= 1;
        ctx.history = true;
        if (ms) *ms = std::chrono::duration<float, std::milli>(std::chrono::steady_clock::now() - start).count();
        return 0;
    } catch (...) { return -99; }
}
} // extern "C"
