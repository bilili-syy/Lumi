#include "photon_matting_impl.hpp"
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

struct OrtMatte final : MatteContext {
    HMODULE dll = nullptr;
    bool owned = false;
    const OrtApi* api = nullptr;
    OrtEnv* env = nullptr;
    OrtSessionOptions* opts = nullptr;
    OrtSession* session = nullptr;
    OrtMemoryInfo* memory = nullptr;
    OrtValue* rgb = nullptr;
    OrtValue* alpha = nullptr;
    OrtValue* recurrent[2][4]{};

    ~OrtMatte() override {
        if (api) {
            if (rgb) api->ReleaseValue(rgb);
            if (alpha) api->ReleaseValue(alpha);
            for (auto& bank : recurrent)
                for (auto* value : bank) if (value) api->ReleaseValue(value);
            if (memory) api->ReleaseMemoryInfo(memory);
            if (session) api->ReleaseSession(session);
            if (opts) api->ReleaseSessionOptions(opts);
            if (env) api->ReleaseEnv(env);
        }
        if (dll && owned) FreeLibrary(dll);
    }
    void check(OrtStatus* status) {
        if (!status) return;
        std::unique_ptr<OrtStatus, decltype(api->ReleaseStatus)> guard(status, api->ReleaseStatus);
        throw std::runtime_error(api->GetErrorMessage(status));
    }
    void validate(bool output) {
        OrtAllocator* allocator = nullptr;
        check(api->GetAllocatorWithDefaultOptions(&allocator));
        size_t count = 0;
        check((output ? api->SessionGetOutputCount : api->SessionGetInputCount)(session, &count));
        if (count != 5 && !(output && count == 6)) throw std::runtime_error("Unexpected ORT RVM tensor count");
        const auto names = output ? outputs : inputs;
        bool seen[6]{};
        for (size_t index = 0; index < count; ++index) {
            char* name = nullptr;
            check((output ? api->SessionGetOutputName : api->SessionGetInputName)(session, index, allocator, &name));
            size_t i = 0;
            while (i < count && std::strcmp(names[i], name)) ++i;
            allocator->Free(allocator, name);
            if (i == count || seen[i]) throw std::runtime_error("Invalid ORT RVM tensor names");
            seen[i] = true;
            OrtTypeInfo* info = nullptr;
            check((output ? api->SessionGetOutputTypeInfo : api->SessionGetInputTypeInfo)(session, index, &info));
            std::unique_ptr<OrtTypeInfo, decltype(api->ReleaseTypeInfo)> guard(info, api->ReleaseTypeInfo);
            const OrtTensorTypeAndShapeInfo* tensor = nullptr;
            check(api->CastTypeInfoToTensorInfo(info, &tensor));
            if (!tensor) throw std::runtime_error("Expected ORT tensor");
            ONNXTensorElementDataType type;
            size_t rank = 0;
            check(api->GetTensorElementType(tensor, &type));
            check(api->GetDimensionsCount(tensor, &rank));
            Shape dims{};
            if (rank == 4) check(api->GetDimensions(tensor, dims.data(), rank));
            if (type != ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT || dims != shape(output, i))
                throw std::runtime_error(std::string("Invalid ORT float32 NCHW tensor: ") + names[i]);
        }
    }
    void bind(OrtValue*& value, Shape s, float* data) {
        check(api->CreateTensorWithDataAsOrtValue(memory, data, s[1]*s[2]*s[3]*sizeof(float),
            s.data(), s.size(), ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &value));
    }
    bool run() override {
        const OrtValue* in[5] = {rgb};
        OrtValue* out[5] = {alpha};
        for (int i = 1; i < 5; ++i) {
            in[i] = recurrent[current][i-1];
            out[i] = recurrent[1-current][i-1];
        }
        OrtStatus* status = api->Run(session, nullptr, inputs, in, 5, outputs, 5, out);
        if (!status) return true;
        api->ReleaseStatus(status);
        return false;
    }
};

std::unique_ptr<MatteContext> create_backend(const char* path, int threads, int) {
    auto c = std::make_unique<OrtMatte>();
    c->backend = "ort-cpu";
    std::string error;
    c->dll = load_onnxruntime_dll(c->owned, error);
    if (!c->dll) throw std::runtime_error(error);
    auto get_base = reinterpret_cast<OrtGetApiBaseFn>(reinterpret_cast<void*>(GetProcAddress(c->dll, "OrtGetApiBase")));
    const auto* base = get_base ? get_base() : nullptr;
    c->api = base && base->GetApi ? base->GetApi(kRequestedOrtApiVersion) : nullptr;
    const auto* api = c->api;
    if (!api) throw std::runtime_error("ORT API v17 unavailable");
    c->check(api->CreateEnv(ORT_LOGGING_LEVEL_WARNING, "photon_matting", &c->env));
    c->check(api->CreateSessionOptions(&c->opts));
    c->check(api->SetIntraOpNumThreads(c->opts, threads));
    c->check(api->SetSessionGraphOptimizationLevel(c->opts, ORT_ENABLE_ALL));
    c->check(api->CreateSession(c->env, utf8_or_ansi_to_wide(path).c_str(), c->opts, &c->session));
    c->validate(false);
    c->validate(true);
    c->check(api->CreateCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, &c->memory));
    c->bind(c->rgb, shapes[0], c->src.data());
    c->bind(c->alpha, shapes[5], c->pha.data());
    for (int b = 0; b < 2; ++b)
        for (int i = 0; i < 4; ++i)
            c->bind(c->recurrent[b][i], shapes[i+1], c->states[b][i].data());
    return c;
}
} // namespace
