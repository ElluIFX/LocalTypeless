#define NOMINMAX
#define _CRT_SECURE_NO_WARNINGS
#include <cstdio>
#include <cstdint>
#include <cstring>
#include <cstdlib>
#include <cmath>
#include <string>
#include <vector>
#include <unordered_set>
#include <exception>
#include <stdexcept>
#include <algorithm>
#include <io.h>
#include <fcntl.h>
#include <windows.h>

struct llama_batch {
    int32_t n_tokens;
    int32_t* token;
    float* embd;
    int32_t* pos;
    int32_t* n_seq_id;
    int32_t** seq_id;
    int8_t* logits;
};

struct llama_model_params {
    void* devices;
    void* tensor_buft_overrides;
    int32_t n_gpu_layers;
    int32_t split_mode;
    int32_t main_gpu;
    const float* tensor_split;
    void* progress_callback;
    void* progress_callback_user_data;
    void* kv_overrides;
    bool vocab_only;
    bool use_mmap;
    bool use_direct_io;
    bool use_mlock;
    bool check_tensors;
    bool use_extra_bufts;
    bool no_host;
    bool no_alloc;
};

struct llama_context_params {
    uint32_t n_ctx;
    uint32_t n_batch;
    uint32_t n_ubatch;
    uint32_t n_seq_max;
    int32_t  n_threads;
    int32_t  n_threads_batch;
    int32_t  rope_scaling_type;
    int32_t  pooling_type;
    int32_t  attention_type;
    int32_t  flash_attn_type;
    float    rope_freq_base;
    float    rope_freq_scale;
    float    yarn_ext_factor;
    float    yarn_attn_factor;
    float    yarn_beta_fast;
    float    yarn_beta_slow;
    uint32_t yarn_orig_ctx;
    float    defrag_thold;
    void*    cb_eval;
    void*    cb_eval_user_data;
    int32_t  type_k;
    int32_t  type_v;
    void*    abort_callback;
    void*    abort_callback_data;
    bool     embeddings;
    bool     offload_kqv;
    bool     no_perf;
    bool     op_offload;
    bool     swa_full;
    bool     kv_unified;
    void*    samplers;
    size_t   n_samplers;
};

struct llama_sampler_chain_params {
    bool no_perf;
};

using fn_void = void(*)();
using fn_bool = bool(*)();
using fn_log_set = void(*)(void(*)(int, const char*, void*), void*);
using fn_model_default_params = llama_model_params(*)();
using fn_model_load = void*(*)(const char*, llama_model_params);
using fn_model_free = void(*)(void*);
using fn_model_get_vocab = void*(*)(void*);
using fn_model_n_embd = int32_t(*)(void*);
using fn_vocab_eos = int32_t(*)(void*);
using fn_vocab_n_tokens = int32_t(*)(void*);
using fn_tokenize = int32_t(*)(void*, const char*, int32_t, int32_t*, int32_t, bool, bool);
using fn_token_to_piece = int32_t(*)(void*, int32_t, char*, int32_t, int32_t, bool);
using fn_ctx_default_params = llama_context_params(*)();
using fn_init_from_model = void*(*)(void*, llama_context_params);
using fn_free = void(*)(void*);
using fn_get_memory = void*(*)(void*);
using fn_memory_clear = void(*)(void*, bool);
using fn_batch_init = llama_batch(*)(int32_t, int32_t, int32_t);
using fn_batch_free = void(*)(llama_batch);
using fn_batch_get_one = llama_batch(*)(int32_t*, int32_t);
using fn_decode = int32_t(*)(void*, llama_batch);
using fn_get_logits_ith = float*(*)(void*, int32_t);
using fn_sampler_chain_default = llama_sampler_chain_params(*)();
using fn_sampler_chain_init = void*(*)(llama_sampler_chain_params);
using fn_sampler_chain_add = void(*)(void*, void*);
using fn_sampler_init_greedy = void*(*)();
using fn_sampler_init_temp = void*(*)(float);
using fn_sampler_init_top_k = void*(*)(int32_t);
using fn_sampler_init_top_p = void*(*)(float, size_t);
using fn_sampler_init_dist = void*(*)(uint32_t);
using fn_sampler_sample = int32_t(*)(void*, void*, int32_t);
using fn_sampler_free = void(*)(void*);

struct LlamaApi {
    fn_void ggml_backend_load_all = nullptr;
    fn_void llama_backend_init = nullptr;
    fn_bool llama_supports_gpu_offload = nullptr;
    fn_log_set llama_log_set = nullptr;
    fn_model_default_params llama_model_default_params = nullptr;
    fn_model_load llama_model_load_from_file = nullptr;
    fn_model_free llama_model_free = nullptr;
    fn_model_get_vocab llama_model_get_vocab = nullptr;
    fn_model_n_embd llama_model_n_embd = nullptr;
    fn_vocab_eos llama_vocab_eos = nullptr;
    fn_vocab_n_tokens llama_vocab_n_tokens = nullptr;
    fn_tokenize llama_tokenize = nullptr;
    fn_token_to_piece llama_token_to_piece = nullptr;
    fn_ctx_default_params llama_context_default_params = nullptr;
    fn_init_from_model llama_init_from_model = nullptr;
    fn_free llama_free = nullptr;
    fn_get_memory llama_get_memory = nullptr;
    fn_memory_clear llama_memory_clear = nullptr;
    fn_batch_init llama_batch_init = nullptr;
    fn_batch_free llama_batch_free = nullptr;
    fn_batch_get_one llama_batch_get_one = nullptr;
    fn_decode llama_decode = nullptr;
    fn_get_logits_ith llama_get_logits_ith = nullptr;
    fn_sampler_chain_default llama_sampler_chain_default_params = nullptr;
    fn_sampler_chain_init llama_sampler_chain_init = nullptr;
    fn_sampler_chain_add llama_sampler_chain_add = nullptr;
    fn_sampler_init_greedy llama_sampler_init_greedy = nullptr;
    fn_sampler_init_temp llama_sampler_init_temp = nullptr;
    fn_sampler_init_top_k llama_sampler_init_top_k = nullptr;
    fn_sampler_init_top_p llama_sampler_init_top_p = nullptr;
    fn_sampler_init_dist llama_sampler_init_dist = nullptr;
    fn_sampler_sample llama_sampler_sample = nullptr;
    fn_sampler_free llama_sampler_free = nullptr;
};

static LlamaApi g_api;
static bool g_verbose = false;

static void SilentLogCallback(int level, const char* text, void*) {
    if ((g_verbose || level == 4) && text && *text) {
        fputs(text, stderr);
    }
}

static bool ReadExact(FILE* f, void* buf, size_t n) {
    return n == 0 || fread(buf, 1, n, f) == n;
}

static bool WriteExact(FILE* f, const void* buf, size_t n) {
    return n == 0 || fwrite(buf, 1, n, f) == n;
}

template <typename T>
static bool ReadVal(FILE* f, T& v) {
    return ReadExact(f, &v, sizeof(T));
}

template <typename T>
static bool WriteVal(FILE* f, const T& v) {
    return WriteExact(f, &v, sizeof(T));
}

static bool ReadString(FILE* f, std::string& s) {
    int32_t len = 0;
    if (!ReadVal(f, len) || len < 0 || len > 16 * 1024 * 1024) return false;
    s.resize((size_t)len);
    return len == 0 || ReadExact(f, s.data(), (size_t)len);
}

static bool WriteString(FILE* f, const std::string& s) {
    int32_t len = (int32_t)s.size();
    return WriteVal(f, len) && (len == 0 || WriteExact(f, s.data(), (size_t)len));
}

static bool ContainsPunctuationUtf8(const std::string& s) {
    static const char* puncs[] = {
        "\xEF\xBC\x8C", "\xE3\x80\x82", "\xEF\xBC\x9F", "\xEF\xBC\x81",
        "\xE3\x80\x81", "\xEF\xBC\x9B", "\xEF\xBC\x9A"
    };
    for (unsigned char c : s) {
        if (c == ',' || c == '.' || c == '?' || c == '!' || c == ';' || c == ':') return true;
    }
    for (const char* p : puncs) {
        if (s.find(p) != std::string::npos) return true;
    }
    return false;
}

struct SessionState {
    std::string modelPath;
    int32_t nCtx = 2048;
    int32_t nBatch = 4096;
    int32_t nUbatch = 512;
    int32_t nThreads = 0;
    bool requestedGpu = false;
    bool usingGpu = false;
    std::string fallbackReason;

    void* model = nullptr;
    void* vocab = nullptr;
    void* ctx = nullptr;
    int32_t nEmbd = 0;
    int32_t eosToken = -1;
    int32_t vocabSize = 0;

    void Free() {
        if (ctx) { g_api.llama_free(ctx); ctx = nullptr; }
        if (model) { g_api.llama_model_free(model); model = nullptr; }
        vocab = nullptr;
    }

    bool Load(bool wantGpu, std::string& errOut) {
        Free();
        bool supportsGpu = g_api.llama_supports_gpu_offload();
        bool gpuAvail = wantGpu && supportsGpu;
        if (wantGpu && !supportsGpu && fallbackReason.empty()) {
            fallbackReason = "Vulkan GPU offload unavailable";
        }

        auto mp = g_api.llama_model_default_params();
        mp.n_gpu_layers = gpuAvail ? -1 : 0;
        mp.use_mmap = true;
        void* nullDev = nullptr;
        if (!gpuAvail) mp.devices = &nullDev;

        model = g_api.llama_model_load_from_file(modelPath.c_str(), mp);
        if (!model && gpuAvail) {
            gpuAvail = false;
            if (fallbackReason.empty()) fallbackReason = "Vulkan GGUF model load failed";
            mp.n_gpu_layers = 0;
            mp.devices = &nullDev;
            model = g_api.llama_model_load_from_file(modelPath.c_str(), mp);
        }
        if (!model) {
            errOut = "Failed to load GGUF model: " + modelPath;
            return false;
        }

        usingGpu = gpuAvail;
        vocab = g_api.llama_model_get_vocab(model);
        nEmbd = g_api.llama_model_n_embd(model);
        eosToken = g_api.llama_vocab_eos(vocab);
        vocabSize = g_api.llama_vocab_n_tokens(vocab);

        SYSTEM_INFO si;
        GetSystemInfo(&si);
        int cpuCount = std::max(1, (int)si.dwNumberOfProcessors);

        auto cp = g_api.llama_context_default_params();
        cp.n_ctx = (uint32_t)std::max(512, nCtx);
        cp.n_batch = (uint32_t)std::max(512, nBatch);
        cp.n_ubatch = (uint32_t)std::max(128, std::min(nUbatch, nBatch));
        cp.n_seq_max = 1;
        cp.n_threads = nThreads > 0 ? nThreads : std::max(1, cpuCount / 2);
        cp.n_threads_batch = nThreads > 0 ? nThreads : cpuCount;
        cp.pooling_type = 0;
        cp.flash_attn_type = 1;
        cp.offload_kqv = true;
        cp.embeddings = false;
        cp.no_perf = true;

        ctx = g_api.llama_init_from_model(model, cp);
        if (!ctx) {
            Free();
            errOut = "Failed to initialize llama context";
            return false;
        }
        return true;
    }

    bool FallbackToCpu(const std::string& reason, std::string& errOut) {
        if (!usingGpu) return false;
        fallbackReason = reason.empty() ? "Vulkan runtime error" : reason;
        return Load(false, errOut);
    }

    int DecodeEmbeddings(const float* embd, int32_t nTokens, const int32_t* pos, int32_t posCount, const int32_t* logitsIdx, int32_t logitsCount) {
        int32_t cap = std::max(std::max(posCount, nTokens), 2048);
        llama_batch batch = g_api.llama_batch_init(cap, nEmbd, 1);
        memcpy(batch.embd, embd, (size_t)nTokens * (size_t)nEmbd * sizeof(float));
        if (pos && posCount > 0) {
            memcpy(batch.pos, pos, (size_t)posCount * sizeof(int32_t));
        } else {
            for (int32_t i = 0; i < nTokens; i++) batch.pos[i] = i;
        }
        batch.n_tokens = nTokens;
        for (int32_t i = 0; i < nTokens; i++) {
            batch.n_seq_id[i] = 1;
            batch.seq_id[i][0] = 0;
            batch.logits[i] = 0;
        }
        if (logitsIdx && logitsCount > 0) {
            for (int32_t i = 0; i < logitsCount; i++) {
                if (logitsIdx[i] >= 0 && logitsIdx[i] < nTokens) batch.logits[logitsIdx[i]] = 1;
            }
        } else if (nTokens > 0) {
            batch.logits[nTokens - 1] = 1;
        }
        int rc = -1;
        try {
            rc = g_api.llama_decode(ctx, batch);
        } catch (...) {
            g_api.llama_batch_free(batch);
            throw;
        }
        g_api.llama_batch_free(batch);
        return rc;
    }
};

static bool LoadLlamaApi(const std::string& runtimeDir) {
    char prevDir[MAX_PATH] = {};
    GetCurrentDirectoryA(MAX_PATH, prevDir);
    if (!runtimeDir.empty()) SetCurrentDirectoryA(runtimeDir.c_str());

    HMODULE ggml = LoadLibraryA("ggml.dll");
    HMODULE llama = LoadLibraryA("llama.dll");
    if (!ggml || !llama) {
        SetCurrentDirectoryA(prevDir);
        return false;
    }

#define LOAD_SYM(mod, name) g_api.name = (decltype(g_api.name))GetProcAddress(mod, #name); if (!g_api.name) return false
    LOAD_SYM(ggml, ggml_backend_load_all);
    LOAD_SYM(llama, llama_backend_init);
    LOAD_SYM(llama, llama_supports_gpu_offload);
    LOAD_SYM(llama, llama_log_set);
    LOAD_SYM(llama, llama_model_default_params);
    LOAD_SYM(llama, llama_model_load_from_file);
    LOAD_SYM(llama, llama_model_free);
    LOAD_SYM(llama, llama_model_get_vocab);
    LOAD_SYM(llama, llama_model_n_embd);
    LOAD_SYM(llama, llama_vocab_eos);
    LOAD_SYM(llama, llama_vocab_n_tokens);
    LOAD_SYM(llama, llama_tokenize);
    LOAD_SYM(llama, llama_token_to_piece);
    LOAD_SYM(llama, llama_context_default_params);
    LOAD_SYM(llama, llama_init_from_model);
    LOAD_SYM(llama, llama_free);
    LOAD_SYM(llama, llama_get_memory);
    LOAD_SYM(llama, llama_memory_clear);
    LOAD_SYM(llama, llama_batch_init);
    LOAD_SYM(llama, llama_batch_free);
    LOAD_SYM(llama, llama_batch_get_one);
    LOAD_SYM(llama, llama_decode);
    LOAD_SYM(llama, llama_get_logits_ith);
    LOAD_SYM(llama, llama_sampler_chain_default_params);
    LOAD_SYM(llama, llama_sampler_chain_init);
    LOAD_SYM(llama, llama_sampler_chain_add);
    LOAD_SYM(llama, llama_sampler_init_greedy);
    LOAD_SYM(llama, llama_sampler_init_temp);
    LOAD_SYM(llama, llama_sampler_init_top_k);
    LOAD_SYM(llama, llama_sampler_init_top_p);
    LOAD_SYM(llama, llama_sampler_init_dist);
    LOAD_SYM(llama, llama_sampler_sample);
    LOAD_SYM(llama, llama_sampler_free);
#undef LOAD_SYM

    g_api.llama_log_set(SilentLogCallback, nullptr);
    g_api.ggml_backend_load_all();
    g_api.llama_backend_init();
    (void)g_api.llama_supports_gpu_offload();

    SetCurrentDirectoryA(prevDir);
    return true;
}

int main(int argc, char** argv) {
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);

    // Detach binary protocol stdout from fd 1 so native library stdout cannot corrupt frames
    int protoFd = _dup(_fileno(stdout));
    _dup2(_fileno(stderr), _fileno(stdout));
    FILE* out = _fdopen(protoFd, "wb");
    if (!out) out = stdout;

    const char* vlog = getenv("LOCALTYPELESS_LLAMA_LOG");
    g_verbose = (vlog && strcmp(vlog, "1") == 0);

    std::string runtimeDir;
    for (int i = 1; i + 1 < argc; i++) {
        if (strcmp(argv[i], "--runtime-dir") == 0) {
            runtimeDir = argv[i + 1];
            break;
        }
    }
    if (runtimeDir.empty()) {
        char exePath[MAX_PATH] = {};
        GetModuleFileNameA(nullptr, exePath, MAX_PATH);
        std::string s(exePath);
        auto pos = s.find_last_of("\\/");
        if (pos != std::string::npos) runtimeDir = s.substr(0, pos);
    }

    if (!LoadLlamaApi(runtimeDir)) {
        fprintf(stderr, "LlamaHost: failed to load llama.dll / ggml.dll from %s\n", runtimeDir.c_str());
        return 2;
    }

    SessionState sess;
    uint8_t op = 0;
    while (ReadVal(stdin, op)) {
        if (op == 1) { // INIT
            uint8_t useGpu = 0;
            if (!ReadString(stdin, sess.modelPath) || !ReadVal(stdin, useGpu) ||
                !ReadVal(stdin, sess.nCtx) || !ReadVal(stdin, sess.nBatch) ||
                !ReadVal(stdin, sess.nUbatch) || !ReadVal(stdin, sess.nThreads)) break;
            sess.requestedGpu = (useGpu != 0);
            sess.fallbackReason.clear();
            std::string err;
            bool ok = sess.Load(sess.requestedGpu, err);
            WriteVal(out, (uint8_t)(ok ? 1 : 0));
            WriteVal(out, (uint8_t)(sess.usingGpu ? 1 : 0));
            WriteVal(out, sess.nEmbd);
            WriteVal(out, sess.eosToken);
            WriteVal(out, sess.vocabSize);
            WriteString(out, sess.fallbackReason);
            WriteString(out, err);
            fflush(out);
        } else if (op == 2) { // TOKENIZE
            std::string text;
            uint8_t addSpecial = 0, parseSpecial = 1;
            if (!ReadString(stdin, text) || !ReadVal(stdin, addSpecial) || !ReadVal(stdin, parseSpecial)) break;
            std::vector<int32_t> buf(text.size() + 32);
            int32_t n = g_api.llama_tokenize(sess.vocab, text.data(), (int32_t)text.size(),
                buf.data(), (int32_t)buf.size(), addSpecial != 0, parseSpecial != 0);
            if (n < 0) {
                buf.resize((size_t)(-n) + 8);
                n = g_api.llama_tokenize(sess.vocab, text.data(), (int32_t)text.size(),
                    buf.data(), (int32_t)buf.size(), addSpecial != 0, parseSpecial != 0);
            }
            if (n < 0) n = 0;
            WriteVal(out, (uint8_t)1);
            WriteVal(out, n);
            if (n > 0) WriteExact(out, buf.data(), (size_t)n * sizeof(int32_t));
            fflush(out);
        } else if (op == 3) { // GENERATE
            int32_t nTokens = 0, posCount = 0, topK = 50, maxNew = 512, stopCount = 0, repeatWindow = 15;
            float temp = 0.0f, topP = 1.0f;
            uint32_t seed = 1;
            uint8_t checkPuncAt30 = 0;
            if (!ReadVal(stdin, nTokens)) break;
            std::vector<float> embd((size_t)nTokens * (size_t)sess.nEmbd);
            if (!ReadExact(stdin, embd.data(), embd.size() * sizeof(float))) break;
            if (!ReadVal(stdin, posCount)) break;
            std::vector<int32_t> pos((size_t)posCount);
            if (posCount > 0 && !ReadExact(stdin, pos.data(), pos.size() * sizeof(int32_t))) break;
            if (!ReadVal(stdin, temp) || !ReadVal(stdin, topK) || !ReadVal(stdin, topP) ||
                !ReadVal(stdin, seed) || !ReadVal(stdin, maxNew) || !ReadVal(stdin, stopCount)) break;
            std::vector<int32_t> stops((size_t)stopCount);
            if (stopCount > 0 && !ReadExact(stdin, stops.data(), stops.size() * sizeof(int32_t))) break;
            if (!ReadVal(stdin, repeatWindow) || !ReadVal(stdin, checkPuncAt30)) break;

            std::string resultText, err;
            bool ok = false, aborted = false;
            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    resultText.clear();
                    aborted = false;
                    g_api.llama_memory_clear(g_api.llama_get_memory(sess.ctx), true);
                    int rc = sess.DecodeEmbeddings(embd.data(), nTokens, pos.empty() ? nullptr : pos.data(), posCount, nullptr, 0);
                    if (rc != 0) throw std::runtime_error("llama_decode prefill returned " + std::to_string(rc));

                    auto sp = g_api.llama_sampler_chain_default_params();
                    sp.no_perf = true;
                    void* chain = g_api.llama_sampler_chain_init(sp);
                    if (temp <= 0.001f) {
                        g_api.llama_sampler_chain_add(chain, g_api.llama_sampler_init_greedy());
                    } else {
                        if (topK > 0) g_api.llama_sampler_chain_add(chain, g_api.llama_sampler_init_top_k(topK));
                        if (topP < 1.0f) g_api.llama_sampler_chain_add(chain, g_api.llama_sampler_init_top_p(topP, 1));
                        g_api.llama_sampler_chain_add(chain, g_api.llama_sampler_init_temp(temp));
                        g_api.llama_sampler_chain_add(chain, g_api.llama_sampler_init_dist(seed));
                    }

                    std::vector<int32_t> generated;
                    generated.reserve(128);
                    char pieceBuf[256];
                    int32_t token = g_api.llama_sampler_sample(chain, sess.ctx, -1);
                    for (int step = 0; step < maxNew; step++) {
                        if (token == sess.eosToken || std::find(stops.begin(), stops.end(), token) != stops.end()) break;
                        llama_batch b1 = g_api.llama_batch_get_one(&token, 1);
                        if (g_api.llama_decode(sess.ctx, b1) != 0) break;

                        generated.push_back(token);
                        int32_t pn = g_api.llama_token_to_piece(sess.vocab, token, pieceBuf, sizeof(pieceBuf), 0, true);
                        if (pn > 0) resultText.append(pieceBuf, (size_t)pn);

                        if (repeatWindow > 0 && (int32_t)generated.size() >= repeatWindow) {
                            std::unordered_set<int32_t> uniq(generated.end() - repeatWindow, generated.end());
                            if (uniq.size() <= 3) { aborted = true; break; }
                            if (checkPuncAt30 && generated.size() == 30 && !ContainsPunctuationUtf8(resultText)) {
                                aborted = true; break;
                            }
                        }
                        token = g_api.llama_sampler_sample(chain, sess.ctx, -1);
                    }
                    g_api.llama_sampler_free(chain);
                    ok = true;
                    break;
                } catch (const std::exception& ex) {
                    if (attempt == 0 && sess.FallbackToCpu(std::string("Vulkan decode: ") + ex.what(), err)) continue;
                    err = ex.what();
                    break;
                }
            }
            WriteVal(out, (uint8_t)(ok ? 1 : 0));
            WriteVal(out, (uint8_t)(sess.usingGpu ? 1 : 0));
            WriteVal(out, (uint8_t)(aborted ? 1 : 0));
            WriteString(out, resultText);
            WriteString(out, sess.fallbackReason);
            WriteString(out, err);
            fflush(out);
        } else if (op == 4) { // ALIGN_LOGITS
            int32_t nTokens = 0, posCount = 0, tsCount = 0, maxClass = 4000;
            if (!ReadVal(stdin, nTokens)) break;
            std::vector<float> embd((size_t)nTokens * (size_t)sess.nEmbd);
            if (!ReadExact(stdin, embd.data(), embd.size() * sizeof(float))) break;
            if (!ReadVal(stdin, posCount)) break;
            std::vector<int32_t> pos((size_t)posCount);
            if (posCount > 0 && !ReadExact(stdin, pos.data(), pos.size() * sizeof(int32_t))) break;
            if (!ReadVal(stdin, tsCount)) break;
            std::vector<int32_t> tsPos((size_t)tsCount);
            if (tsCount > 0 && !ReadExact(stdin, tsPos.data(), tsPos.size() * sizeof(int32_t))) break;
            if (!ReadVal(stdin, maxClass)) break;

            std::vector<int32_t> bestIds((size_t)tsCount, 0);
            std::string err;
            bool ok = false;
            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    g_api.llama_memory_clear(g_api.llama_get_memory(sess.ctx), true);
                    int rc = sess.DecodeEmbeddings(embd.data(), nTokens, pos.empty() ? nullptr : pos.data(), posCount,
                        tsPos.empty() ? nullptr : tsPos.data(), tsCount);
                    if (rc != 0) throw std::runtime_error("llama_decode align returned " + std::to_string(rc));

                    int32_t limit = std::min(maxClass, sess.vocabSize);
                    for (int32_t i = 0; i < tsCount; i++) {
                        const float* logits = g_api.llama_get_logits_ith(sess.ctx, tsPos[i]);
                        int32_t best = 0;
                        float bestVal = -1e30f;
                        if (logits) {
                            for (int32_t k = 0; k < limit; k++) {
                                if (logits[k] > bestVal) { bestVal = logits[k]; best = k; }
                            }
                        }
                        bestIds[i] = best;
                    }
                    ok = true;
                    break;
                } catch (const std::exception& ex) {
                    if (attempt == 0 && sess.FallbackToCpu(std::string("Aligner Vulkan: ") + ex.what(), err)) continue;
                    err = ex.what();
                    break;
                }
            }
            WriteVal(out, (uint8_t)(ok ? 1 : 0));
            WriteVal(out, (uint8_t)(sess.usingGpu ? 1 : 0));
            WriteVal(out, tsCount);
            if (tsCount > 0) WriteExact(out, bestIds.data(), bestIds.size() * sizeof(int32_t));
            WriteString(out, sess.fallbackReason);
            WriteString(out, err);
            fflush(out);
        } else if (op == 5) { // SHUTDOWN
            break;
        } else {
            break;
        }
    }

    sess.Free();
    if (out && out != stdout) fclose(out);
    return 0;
}
