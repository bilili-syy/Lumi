#include "photon_depth.h"
#include "depth_stabilizer.hpp"

#include <MNN/Interpreter.hpp>
#include <MNN/MNNForwardType.h>
#include <MNN/Tensor.hpp>

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <exception>
#include <memory>
#include <mutex>
#include <new>
#include <string>
#include <vector>

#if defined(__ANDROID__)
#include <dlfcn.h>
#endif

namespace {

void write_error(char* err_buf, int err_buf_len, const char* msg) {
    if (err_buf == nullptr || err_buf_len <= 0) {
        return;
    }
    if (msg == nullptr) {
        err_buf[0] = '\0';
        return;
    }
    std::snprintf(err_buf, static_cast<std::size_t>(err_buf_len), "%s", msg);
}

bool is_float32_tensor(const MNN::Tensor* tensor) {
    if (tensor == nullptr) {
        return false;
    }
    const halide_type_t t = tensor->getType();
    return t.code == halide_type_float && t.bits == 32 && t.lanes == 1;
}

struct PhotonDepthMnnContext {
    MNN::Interpreter* net = nullptr;
    MNN::Session* session = nullptr;
    MNN::Tensor* input_device = nullptr;
    MNN::Tensor* output_device = nullptr;
    MNN::Tensor* input_host = nullptr;
    MNN::Tensor* output_host = nullptr;

    int width = 0;
    int height = 0;
    const char* backend_name = "mnn-cpu";
    std::vector<uint8_t> luma_buf;
    photon::DepthStabilizer stabilizer;

    ~PhotonDepthMnnContext() {
        if (input_host != nullptr) {
            MNN::Tensor::destroy(input_host);
            input_host = nullptr;
        }
        if (output_host != nullptr) {
            MNN::Tensor::destroy(output_host);
            output_host = nullptr;
        }
        if (net != nullptr && session != nullptr) {
            net->releaseSession(session);
            session = nullptr;
        }
        if (net != nullptr) {
            MNN::Interpreter::destroy(net);
            net = nullptr;
        }
    }
};

}  // namespace

// Depth and matting share one plugin registration and the same backend checks.
namespace photon {
MNN::Session* create_mnn_session(
    MNN::Interpreter*& net,
    const char* model_path,
    int num_threads,
    int backend_preference,
    const char*& out_backend_name)
{
    MNN::BackendConfig backend_cfg;
    backend_cfg.precision = MNN::BackendConfig::Precision_Low;
    backend_cfg.memory = MNN::BackendConfig::Memory_Normal;
    backend_cfg.power = MNN::BackendConfig::Power_High;

    MNN::ScheduleConfig cfg;
    cfg.backupType = MNN_FORWARD_CPU;
    cfg.backendConfig = &backend_cfg;

    // A CPU fallback on the same interpreter can still see the OpenCL cache path.
    static std::mutex cache_mutex;
    std::unique_lock<std::mutex> cache_lock(cache_mutex, std::defer_lock);
    if (backend_preference == PHOTON_DEPTH_BACKEND_OPENCL ||
        backend_preference == PHOTON_DEPTH_BACKEND_VULKAN) {
        const bool opencl = backend_preference == PHOTON_DEPTH_BACKEND_OPENCL;
        cfg.type = opencl ? MNN_FORWARD_OPENCL : MNN_FORWARD_VULKAN;
        // AUTO selects images on Adreno in MNN 3.6.2.
        cfg.mode = opencl ? MNN_GPU_TUNING_FAST : MNN_GPU_TUNING_WIDE;
        auto try_gpu = [&]() -> MNN::Session* {
            MNN::Session* gpu = nullptr;
            try {
                gpu = net->createSession(cfg);
                // A non-null session can still have failed resize or silently selected CPU.
                int backends[4] = {};
                int resize_status = -1;
                if (gpu && net->getSessionInfo(gpu, MNN::Interpreter::BACKENDS, backends) &&
                    backends[0] == static_cast<int>(cfg.type) &&
                    net->getSessionInfo(gpu, MNN::Interpreter::RESIZE_STATUS, &resize_status) &&
                    resize_status == 0) {
                    out_backend_name = opencl ? "mnn-opencl" : "mnn-vulkan";
                    return gpu;
                }
            } catch (...) {
                // Release a partially initialized session before retrying.
            }
            if (gpu) net->releaseSession(gpu);
            return nullptr;
        };

        if (opencl) {
            // MNN can also write the cache inside createSession. Both providers and
            // overlapping workers must share the lock for the entire transaction.
            cache_lock.lock();
#if defined(__ANDROID__)
            static const auto plugin = dlopen("libMNN_CL.so", RTLD_NOW | RTLD_GLOBAL);
            (void)plugin; // Keep the split backend registered for the process lifetime.
#endif
            const auto cache = std::string(model_path) + ".clcache";
            auto* file = std::fopen(cache.c_str(), "rb");
            const bool had_cache = file != nullptr;
            if (file) std::fclose(file);
            bool use_cache = true;
            for (int attempt = 0; attempt < 2; ++attempt) {
                if (use_cache) {
                    try { net->setCacheFile(cache.c_str()); } catch (...) {}
                }
                if (auto* gpu = try_gpu()) {
                    // A read-only cache must not invalidate a working session.
                    try { (void)net->updateCacheFile(gpu); } catch (...) {}
                    return gpu;
                }
                if (attempt != 0 || !had_cache) break;

                // MNN retains cacheBuffer even when the file disappears. Start with
                // a fresh interpreter, and bypass the path if removal was denied.
                use_cache = std::remove(cache.c_str()) == 0;
                auto* fresh = MNN::Interpreter::createFromFile(model_path);
                if (!fresh) break;
                MNN::Interpreter::destroy(net);
                net = fresh;
            }
        } else if (auto* gpu = try_gpu()) {
            return gpu;
        }
    }

    cfg.type = MNN_FORWARD_CPU;
    cfg.numThread = num_threads;
    out_backend_name = "mnn-cpu";
    return net->createSession(cfg);
}

}  // namespace photon

extern "C" {

PHOTON_DEPTH_API void* photon_depth_create(
    const char* model_path,
    int width,
    int height,
    int num_threads,
    int backend_preference,
    char* err_buf,
    int err_buf_len)
{
    try {
        write_error(err_buf, err_buf_len, "");

        if (model_path == nullptr || model_path[0] == '\0') {
            write_error(err_buf, err_buf_len, "model_path is null or empty");
            return nullptr;
        }
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096) {
            write_error(err_buf, err_buf_len, "invalid width or height");
            return nullptr;
        }

        const int clamped_threads = (num_threads <= 0) ? 2 : std::clamp(num_threads, 1, 4);

        std::unique_ptr<PhotonDepthMnnContext> ctx(new (std::nothrow) PhotonDepthMnnContext());
        if (!ctx) {
            write_error(err_buf, err_buf_len, "failed to allocate context");
            return nullptr;
        }

        ctx->width = width;
        ctx->height = height;

        if (!ctx->stabilizer.init(width, height)) {
            write_error(err_buf, err_buf_len, "failed to initialize stabilizer");
            return nullptr;
        }

        ctx->net = MNN::Interpreter::createFromFile(model_path);
        if (ctx->net == nullptr) {
            write_error(err_buf, err_buf_len, "MNN::Interpreter::createFromFile failed");
            return nullptr;
        }

        ctx->session = photon::create_mnn_session(ctx->net, model_path, clamped_threads, backend_preference, ctx->backend_name);
        if (ctx->session == nullptr) {
            write_error(err_buf, err_buf_len, "MNN createSession failed (including CPU fallback)");
            return nullptr;
        }

        ctx->input_device = ctx->net->getSessionInput(ctx->session, "image");
        if (ctx->input_device == nullptr) {
            ctx->input_device = ctx->net->getSessionInput(ctx->session, nullptr);
        }
        if (ctx->input_device == nullptr) {
            write_error(err_buf, err_buf_len, "MNN session has no input tensor");
            return nullptr;
        }

        const std::vector<int> expected_in_shape = {1, 3, height, width};
        if (ctx->input_device->shape() != expected_in_shape) {
            ctx->net->resizeTensor(ctx->input_device, expected_in_shape);
            ctx->net->resizeSession(ctx->session);
        }

        ctx->output_device = ctx->net->getSessionOutput(ctx->session, "depth");
        if (ctx->output_device == nullptr) {
            ctx->output_device = ctx->net->getSessionOutput(ctx->session, nullptr);
        }
        if (ctx->output_device == nullptr) {
            write_error(err_buf, err_buf_len, "MNN session has no output tensor");
            return nullptr;
        }

        if (!is_float32_tensor(ctx->input_device)) {
            write_error(err_buf, err_buf_len, "MNN input tensor must be float32");
            return nullptr;
        }
        if (!is_float32_tensor(ctx->output_device)) {
            write_error(err_buf, err_buf_len, "MNN output tensor must be float32");
            return nullptr;
        }

        const std::size_t expected_pixels = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        const std::size_t expected_in_bytes = expected_pixels * 3u * sizeof(float);
        const std::size_t expected_out_bytes = expected_pixels * sizeof(float);

        const std::vector<int> out_shape = ctx->output_device->shape();
        bool out_shape_ok = false;
        if (out_shape.size() == 4 && out_shape[0] == 1 && out_shape[1] == 1 &&
            out_shape[2] == height && out_shape[3] == width) {
            out_shape_ok = true;
        } else if (out_shape.size() == 3 && out_shape[0] == 1 &&
                   out_shape[1] == height && out_shape[2] == width) {
            out_shape_ok = true;
        }

        if (!out_shape_ok) {
            char msg[160];
            std::snprintf(
                msg,
                sizeof(msg),
                "MNN output tensor shape mismatch: expected [1,1,%d,%d] or [1,%d,%d] (elements=%d)",
                height,
                width,
                height,
                width,
                ctx->output_device->elementSize());
            write_error(err_buf, err_buf_len, msg);
            return nullptr;
        }

        ctx->input_host = MNN::Tensor::create<float>(expected_in_shape, nullptr, MNN::Tensor::CAFFE);
        if (!is_float32_tensor(ctx->input_host) ||
            ctx->input_host->host<float>() == nullptr ||
            ctx->input_host->usize() < expected_in_bytes) {
            write_error(err_buf, err_buf_len, "MNN input host tensor allocation or float32 byte-size check failed");
            return nullptr;
        }

        ctx->output_host = new (std::nothrow) MNN::Tensor(ctx->output_device, MNN::Tensor::CAFFE, true);
        if (!is_float32_tensor(ctx->output_host) ||
            ctx->output_host->host<float>() == nullptr ||
            ctx->output_host->usize() < expected_out_bytes ||
            static_cast<std::size_t>(ctx->output_host->elementSize()) < expected_pixels) {
            write_error(err_buf, err_buf_len, "MNN output host tensor allocation or float32 byte-size check failed");
            return nullptr;
        }

        ctx->luma_buf.assign(expected_pixels, 0);
        return ctx.release();
    } catch (const std::exception& e) {
        write_error(err_buf, err_buf_len, e.what());
        return nullptr;
    } catch (...) {
        write_error(err_buf, err_buf_len, "unhandled C++ exception in photon_depth_create");
        return nullptr;
    }
}

PHOTON_DEPTH_API void photon_depth_destroy(void* handle) {
    try {
        if (handle == nullptr) {
            return;
        }
        auto* ctx = static_cast<PhotonDepthMnnContext*>(handle);
        delete ctx;
    } catch (...) {
    }
}

PHOTON_DEPTH_API void photon_depth_reset_stabilizer(void* handle) {
    try {
        if (handle == nullptr) {
            return;
        }
        auto* ctx = static_cast<PhotonDepthMnnContext*>(handle);
        ctx->stabilizer.reset();
    } catch (...) {
    }
}

PHOTON_DEPTH_API int photon_depth_infer_rgba8(
    void* handle,
    const uint8_t* rgba,
    int stride_bytes,
    int flip_y,
    uint8_t* out_near_r8,
    float* out_infer_ms,
    int* out_scene_cut)
{
    try {
        if (out_infer_ms != nullptr) {
            *out_infer_ms = 0.0f;
        }
        if (out_scene_cut != nullptr) {
            *out_scene_cut = 0;
        }
        if (handle == nullptr || rgba == nullptr || out_near_r8 == nullptr) {
            return -1;
        }

        auto* ctx = static_cast<PhotonDepthMnnContext*>(handle);
        const int width = ctx->width;
        const int height = ctx->height;
        const int min_stride = width * 4;
        if (stride_bytes == 0) {
            stride_bytes = min_stride;
        }
        if (stride_bytes < min_stride) {
            return -2;
        }

        const auto t0 = std::chrono::steady_clock::now();

        const std::size_t plane_size = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        float* dst_r = ctx->input_host->host<float>();
        float* dst_g = dst_r + plane_size;
        float* dst_b = dst_g + plane_size;
        uint8_t* luma = ctx->luma_buf.data();

        constexpr float kInv255 = 1.0f / 255.0f;
        const bool do_flip = (flip_y != 0);

        for (int y = 0; y < height; ++y) {
            const int src_y = do_flip ? (height - 1 - y) : y;
            const uint8_t* src_row = rgba + static_cast<std::size_t>(src_y) * static_cast<std::size_t>(stride_bytes);
            const std::size_t row_off = static_cast<std::size_t>(y) * static_cast<std::size_t>(width);

            for (int x = 0; x < width; ++x) {
                const uint8_t r = src_row[x * 4 + 0];
                const uint8_t g = src_row[x * 4 + 1];
                const uint8_t b = src_row[x * 4 + 2];

                const std::size_t idx = row_off + static_cast<std::size_t>(x);
                dst_r[idx] = static_cast<float>(r) * kInv255;
                dst_g[idx] = static_cast<float>(g) * kInv255;
                dst_b[idx] = static_cast<float>(b) * kInv255;
                luma[idx] = static_cast<uint8_t>((77u * r + 150u * g + 29u * b + 128u) >> 8);
            }
        }

        if (!ctx->input_device->copyFromHostTensor(ctx->input_host)) {
            return -3;
        }

        const MNN::ErrorCode run_rc = ctx->net->runSession(ctx->session);
        if (run_rc != MNN::NO_ERROR) {
            return -4;
        }

        if (!ctx->output_device->copyToHostTensor(ctx->output_host)) {
            return -5;
        }

        const int stab_rc = ctx->stabilizer.process(
            ctx->output_host->host<float>(),
            ctx->luma_buf.data(),
            out_near_r8,
            out_scene_cut,
            do_flip);
        if (stab_rc != 0) {
            return -6;
        }

        const auto t1 = std::chrono::steady_clock::now();
        if (out_infer_ms != nullptr) {
            const std::chrono::duration<float, std::milli> elapsed = t1 - t0;
            *out_infer_ms = elapsed.count();
        }

        return 0;
    } catch (...) {
        return -99;
    }
}

PHOTON_DEPTH_API const char* photon_depth_backend_name(void* handle) {
    try {
        if (handle == nullptr) {
            return "invalid";
        }
        auto* ctx = static_cast<PhotonDepthMnnContext*>(handle);
        return ctx->backend_name;
    } catch (...) {
        return "error";
    }
}

}  // extern "C"
