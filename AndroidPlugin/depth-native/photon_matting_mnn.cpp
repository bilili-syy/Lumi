#include "photon_matting_impl.hpp"
#include <MNN/Interpreter.hpp>
#include <MNN/Tensor.hpp>
#include <string>

namespace photon {
MNN::Session* create_mnn_session(
    MNN::Interpreter*& net,
    const char* model_path,
    int num_threads,
    int backend_preference,
    const char*& out_backend_name);
}  // namespace photon

namespace {
using Tensor = MNN::Tensor;
struct MnnMatte final : MatteContext {
    MNN::Interpreter* net = nullptr;
    MNN::Session* session = nullptr;
    Tensor* in[5]{};
    Tensor* out[5]{};
    Tensor* rgb = nullptr;
    Tensor* alpha = nullptr;
    Tensor* recurrent[2][4]{};

    ~MnnMatte() override {
        if (rgb) Tensor::destroy(rgb);
        if (alpha) Tensor::destroy(alpha);
        for (auto& bank : recurrent)
            for (auto* t : bank) if (t) Tensor::destroy(t);
        if (session) net->releaseSession(session);
        if (net) MNN::Interpreter::destroy(net);
    }
    static void validate(Tensor* t, Shape s, const char* name, bool host = false) {
        if (t && t->dimensions() == 4) {
            auto type = t->getType();
            if (type.code == halide_type_float && type.bits == 32 && type.lanes == 1 &&
                t->length(0) == 1 && t->length(1) == s[1] && t->length(2) == s[2] && t->length(3) == s[3] &&
                (!host || (t->host<float>() && t->usize() == s[1]*s[2]*s[3]*sizeof(float)))) return;
        }
        throw std::runtime_error(std::string("Invalid MNN float32 NCHW tensor: ") + name);
    }
    static void bind(Tensor*& host, Shape s, float* data, const char* name) {
        host = Tensor::create<float>(std::vector<int>(s.begin(), s.end()), data, Tensor::CAFFE);
        validate(host, s, name, true);
    }
    bool device_feedback = false;
    bool can_keep_states_on_device() const {
        if (std::string(backend) != "mnn-opencl") return false;
        const auto* cl = net->getBackend(session, in[0]);
        if (!cl) return false;
        for (int i = 0; i < 5; ++i) {
            for (auto* t : {in[i], out[i]}) {
                if (!t->deviceId() || t->host<void>() || net->getBackend(session, t) != cl) return false;
            }
            // RGB is uploaded first, so it too must not overwrite a previous state.
            for (int j = 1; j < 5; ++j)
                if (in[i]->deviceId() == out[j]->deviceId()) return false;
        }
        return true;
    }
    bool run() override {
        if (!in[0]->copyFromHostTensor(rgb)) return false;
        for (int i = 1; i < 5; ++i) {
            // MNN 3.6.2 dispatches two device tensors to OpenCLBackend::copyBetweenDevice
            // (enqueueCopyImage). Only seed with host zeros at startup/reset/scene cut.
            const auto* state = device_feedback && history ? out[i] : recurrent[current][i-1];
            if (!in[i]->copyFromHostTensor(state)) return false;
        }
        if (net->runSession(session) != MNN::NO_ERROR || !out[0]->copyToHostTensor(alpha)) return false;
        if (device_feedback) return true;
        for (int i = 1; i < 5; ++i)
            if (!out[i]->copyToHostTensor(recurrent[1-current][i-1])) return false;
        return true;
    }
};

std::unique_ptr<MatteContext> create_backend(const char* path, int threads, int preference) {
    auto c = std::make_unique<MnnMatte>();
    c->net = MNN::Interpreter::createFromFile(path);
    if (!c->net) throw std::runtime_error("Cannot open RVM MNN model");
    c->session = photon::create_mnn_session(c->net, path, threads, preference, c->backend);
    if (!c->session) throw std::runtime_error("Cannot create RVM MNN session");
    const auto& ins = c->net->getSessionInputAll(c->session);
    const auto& outs = c->net->getSessionOutputAll(c->session);
    if (ins.size() != 5 || outs.size() < 5 || outs.size() > 6)
        throw std::runtime_error("Unexpected MNN RVM tensor count");
    for (int i = 0; i < 5; ++i) {
        c->in[i] = ins.at(inputs[i]);
        c->out[i] = outs.at(outputs[i]);
        c->validate(c->in[i], shape(false, i), inputs[i]);
        c->validate(c->out[i], shape(true, i), outputs[i]);
    }
    if (outs.size() == 6) c->validate(outs.at("fgr"), shape(true, 5), "fgr");
    c->bind(c->rgb, shapes[0], c->src.data(), "src");
    c->bind(c->alpha, shapes[5], c->pha.data(), "pha");
    for (int b = 0; b < 2; ++b)
        for (int i = 0; i < 4; ++i)
            c->bind(c->recurrent[b][i], shapes[i+1], c->states[b][i].data(), inputs[i+1]);
    c->device_feedback = c->can_keep_states_on_device();
    return c;
}
} // namespace
