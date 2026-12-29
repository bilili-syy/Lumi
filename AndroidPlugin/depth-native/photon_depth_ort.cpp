#include "photon_depth.h"
#include "depth_stabilizer.hpp"

#if defined(_WIN32) && defined(__GNUC__) && !defined(_stdcall)
#define _stdcall __stdcall
#endif
#include "onnxruntime_c_api.h"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <exception>
#include <memory>
#include <new>
#include <string>
#include <vector>

namespace {

constexpr uint32_t kRequestedOrtApiVersion = 17;

using OrtGetApiBaseFn = const OrtApiBase* (ORT_API_CALL*)();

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

std::wstring utf8_or_ansi_to_wide(const char* str) {
    if (str == nullptr || str[0] == '\0') {
        return {};
    }
    int len = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, str, -1, nullptr, 0);
    UINT cp = CP_UTF8;
    if (len <= 0) {
        cp = CP_ACP;
        len = MultiByteToWideChar(cp, 0, str, -1, nullptr, 0);
    }
    if (len <= 0) {
        return {};
    }
    std::wstring out(static_cast<std::size_t>(len), L'\0');
    MultiByteToWideChar(cp, 0, str, -1, out.data(), len);
    if (!out.empty() && out.back() == L'\0') {
        out.pop_back();
    }
    return out;
}

std::wstring get_self_directory() {
    HMODULE self_mod = nullptr;
    if (!GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&photon_depth_create),
            &self_mod)) {
        return {};
    }

    wchar_t path_buf[MAX_PATH * 4] = {0};
    DWORD n = GetModuleFileNameW(self_mod, path_buf, static_cast<DWORD>(sizeof(path_buf) / sizeof(path_buf[0])));
    if (n == 0) {
        return {};
    }
    std::wstring full(path_buf, n);
    const std::size_t sep = full.find_last_of(L"\\/");
    if (sep == std::wstring::npos) {
        return {};
    }
    return full.substr(0, sep);
}

HMODULE load_onnxruntime_dll(bool& out_owned, std::string& out_err) {
    out_owned = false;

    const std::wstring self_dir = get_self_directory();
    if (!self_dir.empty()) {
        const std::wstring candidate = self_dir + L"\\onnxruntime.dll";
        HMODULE h = LoadLibraryExW(candidate.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (h != nullptr) {
            out_owned = true;
            return h;
        }
    }

    wchar_t env_buf[MAX_PATH * 4] = {0};
    const DWORD env_len = GetEnvironmentVariableW(
        L"PHOTON_ORT_DLL_PATH",
        env_buf,
        static_cast<DWORD>(sizeof(env_buf) / sizeof(env_buf[0])));
    if (env_len > 0 && env_len < sizeof(env_buf) / sizeof(env_buf[0])) {
        HMODULE h = LoadLibraryExW(env_buf, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (h != nullptr) {
            out_owned = true;
            return h;
        }
    }

    HMODULE h = LoadLibraryW(L"onnxruntime.dll");
    if (h != nullptr) {
        out_owned = true;
        return h;
    }

    char msg[160];
    std::snprintf(
        msg,
        sizeof(msg),
        "failed to load onnxruntime.dll (Win32 error %lu)",
        static_cast<unsigned long>(GetLastError()));
    out_err = msg;
    return nullptr;
}

bool check_ort_status(const OrtApi* api, OrtStatus* status, char* err_buf, int err_buf_len, const char* stage) {
    if (status == nullptr) {
        return true;
    }
    const char* detail = api->GetErrorMessage(status);
    char msg[512];
    std::snprintf(msg, sizeof(msg), "ORT %s failed: %s", stage, detail ? detail : "unknown error");
    write_error(err_buf, err_buf_len, msg);
    api->ReleaseStatus(status);
    return false;
}

struct PhotonDepthOrtContext {
    HMODULE ort_dll = nullptr;
    bool owns_ort_dll = false;
    const OrtApi* api = nullptr;

    OrtEnv* env = nullptr;
    OrtSessionOptions* session_opts = nullptr;
    OrtSession* session = nullptr;
    OrtMemoryInfo* mem_info = nullptr;
    OrtValue* input_tensor = nullptr;
    OrtValue* output_tensor = nullptr;

    std::string input_name;
    std::string output_name;
    std::string backend_name = "ort-cpu";

    int width = 0;
    int height = 0;

    std::vector<float> input_nchw;
    std::vector<float> output_depth;
    std::vector<uint8_t> luma_buf;
    photon::DepthStabilizer stabilizer;

    ~PhotonDepthOrtContext() {
        if (api != nullptr) {
            if (output_tensor != nullptr) {
                api->ReleaseValue(output_tensor);
                output_tensor = nullptr;
            }
            if (input_tensor != nullptr) {
                api->ReleaseValue(input_tensor);
                input_tensor = nullptr;
            }
            if (mem_info != nullptr) {
                api->ReleaseMemoryInfo(mem_info);
                mem_info = nullptr;
            }
            if (session != nullptr) {
                api->ReleaseSession(session);
                session = nullptr;
            }
            if (session_opts != nullptr) {
                api->ReleaseSessionOptions(session_opts);
                session_opts = nullptr;
            }
            if (env != nullptr) {
                api->ReleaseEnv(env);
                env = nullptr;
            }
        }
        if (ort_dll != nullptr && owns_ort_dll) {
            FreeLibrary(ort_dll);
            ort_dll = nullptr;
        }
    }
};

}  // namespace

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
        (void)backend_preference;
        write_error(err_buf, err_buf_len, "");

        if (model_path == nullptr || model_path[0] == '\0') {
            write_error(err_buf, err_buf_len, "model_path is null or empty");
            return nullptr;
        }
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096) {
            write_error(err_buf, err_buf_len, "invalid width or height");
            return nullptr;
        }

        const int clamped_threads = (num_threads <= 0) ? 2 : std::clamp(num_threads, 1, 8);

        std::unique_ptr<PhotonDepthOrtContext> ctx(new (std::nothrow) PhotonDepthOrtContext());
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

        std::string dll_err;
        ctx->ort_dll = load_onnxruntime_dll(ctx->owns_ort_dll, dll_err);
        if (ctx->ort_dll == nullptr) {
            write_error(err_buf, err_buf_len, dll_err.c_str());
            return nullptr;
        }

        auto get_api_base = reinterpret_cast<OrtGetApiBaseFn>(
            reinterpret_cast<void*>(GetProcAddress(ctx->ort_dll, "OrtGetApiBase")));
        if (get_api_base == nullptr) {
            write_error(err_buf, err_buf_len, "onnxruntime.dll missing OrtGetApiBase export");
            return nullptr;
        }

        const OrtApiBase* api_base = get_api_base();
        if (api_base == nullptr || api_base->GetApi == nullptr) {
            write_error(err_buf, err_buf_len, "OrtGetApiBase returned null");
            return nullptr;
        }

        ctx->api = api_base->GetApi(kRequestedOrtApiVersion);
        if (ctx->api == nullptr) {
            write_error(err_buf, err_buf_len, "onnxruntime.dll does not support ORT C API v17");
            return nullptr;
        }

        const OrtApi* api = ctx->api;

        if (!check_ort_status(
                api,
                api->CreateEnv(ORT_LOGGING_LEVEL_WARNING, "photon_depth", &ctx->env),
                err_buf,
                err_buf_len,
                "CreateEnv")) {
            return nullptr;
        }

        if (!check_ort_status(
                api,
                api->CreateSessionOptions(&ctx->session_opts),
                err_buf,
                err_buf_len,
                "CreateSessionOptions")) {
            return nullptr;
        }

        if (!check_ort_status(
                api,
                api->SetIntraOpNumThreads(ctx->session_opts, clamped_threads),
                err_buf,
                err_buf_len,
                "SetIntraOpNumThreads")) {
            return nullptr;
        }

        if (!check_ort_status(
                api,
                api->SetSessionGraphOptimizationLevel(ctx->session_opts, ORT_ENABLE_ALL),
                err_buf,
                err_buf_len,
                "SetSessionGraphOptimizationLevel")) {
            return nullptr;
        }

        const std::wstring w_model_path = utf8_or_ansi_to_wide(model_path);
        if (w_model_path.empty()) {
            write_error(err_buf, err_buf_len, "failed to convert model_path to wide string");
            return nullptr;
        }

        if (!check_ort_status(
                api,
                api->CreateSession(ctx->env, w_model_path.c_str(), ctx->session_opts, &ctx->session),
                err_buf,
                err_buf_len,
                "CreateSession")) {
            return nullptr;
        }

        OrtAllocator* allocator = nullptr;
        if (!check_ort_status(
                api,
                api->GetAllocatorWithDefaultOptions(&allocator),
                err_buf,
                err_buf_len,
                "GetAllocatorWithDefaultOptions")) {
            return nullptr;
        }

        std::size_t num_inputs = 0;
        if (!check_ort_status(api, api->SessionGetInputCount(ctx->session, &num_inputs), err_buf, err_buf_len, "SessionGetInputCount") ||
            num_inputs == 0) {
            if (num_inputs == 0) {
                write_error(err_buf, err_buf_len, "ONNX model has no inputs");
            }
            return nullptr;
        }

        for (std::size_t i = 0; i < num_inputs; ++i) {
            char* name = nullptr;
            if (!check_ort_status(
                    api,
                    api->SessionGetInputName(ctx->session, i, allocator, &name),
                    err_buf,
                    err_buf_len,
                    "SessionGetInputName")) {
                return nullptr;
            }
            if (i == 0) {
                ctx->input_name = name;
            }
            if (std::strcmp(name, "image") == 0) {
                ctx->input_name = name;
                (void)api->AllocatorFree(allocator, name);
                break;
            }
            (void)api->AllocatorFree(allocator, name);
        }

        std::size_t num_outputs = 0;
        if (!check_ort_status(api, api->SessionGetOutputCount(ctx->session, &num_outputs), err_buf, err_buf_len, "SessionGetOutputCount") ||
            num_outputs == 0) {
            if (num_outputs == 0) {
                write_error(err_buf, err_buf_len, "ONNX model has no outputs");
            }
            return nullptr;
        }

        std::size_t selected_output_idx = 0;
        for (std::size_t i = 0; i < num_outputs; ++i) {
            char* name = nullptr;
            if (!check_ort_status(
                    api,
                    api->SessionGetOutputName(ctx->session, i, allocator, &name),
                    err_buf,
                    err_buf_len,
                    "SessionGetOutputName")) {
                return nullptr;
            }
            if (i == 0) {
                ctx->output_name = name;
                selected_output_idx = 0;
            }
            if (std::strcmp(name, "depth") == 0) {
                ctx->output_name = name;
                selected_output_idx = i;
                (void)api->AllocatorFree(allocator, name);
                break;
            }
            (void)api->AllocatorFree(allocator, name);
        }

        std::vector<int64_t> out_shape = {1, 1, height, width};
        OrtTypeInfo* out_type_info = nullptr;
        if (!check_ort_status(
                api,
                api->SessionGetOutputTypeInfo(ctx->session, selected_output_idx, &out_type_info),
                err_buf,
                err_buf_len,
                "SessionGetOutputTypeInfo")) {
            return nullptr;
        }
        if (out_type_info != nullptr) {
            struct TypeInfoGuard {
                const OrtApi* api;
                OrtTypeInfo* ptr;
                ~TypeInfoGuard() { if (ptr != nullptr) api->ReleaseTypeInfo(ptr); }
            } guard{api, out_type_info};

            const OrtTensorTypeAndShapeInfo* tensor_info = nullptr;
            if (!check_ort_status(
                    api,
                    api->CastTypeInfoToTensorInfo(out_type_info, &tensor_info),
                    err_buf,
                    err_buf_len,
                    "CastTypeInfoToTensorInfo")) {
                return nullptr;
            }
            if (tensor_info != nullptr) {
                ONNXTensorElementDataType elem_type = ONNX_TENSOR_ELEMENT_DATA_TYPE_UNDEFINED;
                if (!check_ort_status(
                        api,
                        api->GetTensorElementType(tensor_info, &elem_type),
                        err_buf,
                        err_buf_len,
                        "GetTensorElementType")) {
                    return nullptr;
                }
                if (elem_type != ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT) {
                    write_error(err_buf, err_buf_len, "ONNX output tensor element type must be float32");
                    return nullptr;
                }

                std::size_t dims_count = 0;
                if (!check_ort_status(
                        api,
                        api->GetDimensionsCount(tensor_info, &dims_count),
                        err_buf,
                        err_buf_len,
                        "GetDimensionsCount")) {
                    return nullptr;
                }
                if (dims_count != 3 && dims_count != 4) {
                    write_error(err_buf, err_buf_len, "ONNX output tensor rank must be 3 or 4");
                    return nullptr;
                }

                std::vector<int64_t> model_dims(dims_count, 0);
                if (!check_ort_status(
                        api,
                        api->GetDimensions(tensor_info, model_dims.data(), dims_count),
                        err_buf,
                        err_buf_len,
                        "GetDimensions")) {
                    return nullptr;
                }

                if (dims_count == 3) {
                    if ((model_dims[1] > 0 && model_dims[1] != height) ||
                        (model_dims[2] > 0 && model_dims[2] != width)) {
                        write_error(err_buf, err_buf_len, "ONNX 3D output shape does not match width/height");
                        return nullptr;
                    }
                    out_shape = {1, height, width};
                } else {
                    if ((model_dims[1] > 0 && model_dims[1] != 1) ||
                        (model_dims[2] > 0 && model_dims[2] != height) ||
                        (model_dims[3] > 0 && model_dims[3] != width)) {
                        write_error(err_buf, err_buf_len, "ONNX 4D output shape does not match [1,1,H,W]");
                        return nullptr;
                    }
                    out_shape = {1, 1, height, width};
                }
            }
        }

        const std::size_t pixels = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        ctx->input_nchw.assign(pixels * 3u, 0.0f);
        ctx->output_depth.assign(pixels, 0.0f);
        ctx->luma_buf.assign(pixels, 0);

        if (!check_ort_status(
                api,
                api->CreateCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, &ctx->mem_info),
                err_buf,
                err_buf_len,
                "CreateCpuMemoryInfo")) {
            return nullptr;
        }

        const int64_t in_shape[4] = {1, 3, height, width};
        if (!check_ort_status(
                api,
                api->CreateTensorWithDataAsOrtValue(
                    ctx->mem_info,
                    ctx->input_nchw.data(),
                    ctx->input_nchw.size() * sizeof(float),
                    in_shape,
                    4,
                    ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT,
                    &ctx->input_tensor),
                err_buf,
                err_buf_len,
                "CreateTensorWithDataAsOrtValue(input)")) {
            return nullptr;
        }

        if (!check_ort_status(
                api,
                api->CreateTensorWithDataAsOrtValue(
                    ctx->mem_info,
                    ctx->output_depth.data(),
                    ctx->output_depth.size() * sizeof(float),
                    out_shape.data(),
                    out_shape.size(),
                    ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT,
                    &ctx->output_tensor),
                err_buf,
                err_buf_len,
                "CreateTensorWithDataAsOrtValue(output)")) {
            return nullptr;
        }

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
        auto* ctx = static_cast<PhotonDepthOrtContext*>(handle);
        delete ctx;
    } catch (...) {
    }
}

PHOTON_DEPTH_API void photon_depth_reset_stabilizer(void* handle) {
    try {
        if (handle == nullptr) {
            return;
        }
        auto* ctx = static_cast<PhotonDepthOrtContext*>(handle);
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

        auto* ctx = static_cast<PhotonDepthOrtContext*>(handle);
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
        float* dst_r = ctx->input_nchw.data();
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

        const char* in_names[1] = {ctx->input_name.c_str()};
        const char* out_names[1] = {ctx->output_name.c_str()};
        const OrtValue* inputs[1] = {ctx->input_tensor};
        OrtValue* outputs[1] = {ctx->output_tensor};

        OrtStatus* status = ctx->api->Run(
            ctx->session,
            nullptr,
            in_names,
            inputs,
            1,
            out_names,
            1,
            outputs);
        if (status != nullptr) {
            ctx->api->ReleaseStatus(status);
            return -3;
        }

        const int stab_rc = ctx->stabilizer.process(
            ctx->output_depth.data(),
            ctx->luma_buf.data(),
            out_near_r8,
            out_scene_cut,
            do_flip);
        if (stab_rc != 0) {
            return -4;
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
        auto* ctx = static_cast<PhotonDepthOrtContext*>(handle);
        return ctx->backend_name.c_str();
    } catch (...) {
        return "error";
    }
}

}  // extern "C"
