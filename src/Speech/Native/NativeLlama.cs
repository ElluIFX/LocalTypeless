using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalTypeless.Speech.Native;

internal static unsafe partial class LlamaNative
{
    private const string LibraryName = "llama";

    [StructLayout(LayoutKind.Sequential)]
    internal struct LlamaModelParams
    {
        public nint Devices;
        public nint TensorBuftOverrides;
        public int NGpuLayers;
        public int SplitMode;
        public int MainGpu;
        public nint TensorSplit;
        public nint ProgressCallback;
        public nint ProgressCallbackUserData;
        public nint KvOverrides;
        public byte VocabOnly;
        public byte UseMmap;
        public byte UseDirectIo;
        public byte UseMlock;
        public byte CheckTensors;
        public byte UseExtraBufts;
        public byte NoHost;
        public byte NoAlloc;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LlamaContextParams
    {
        public uint NCtx;
        public uint NBatch;
        public uint NUbatch;
        public uint NSeqMax;
        public int NThreads;
        public int NThreadsBatch;
        public int RopeScalingType;
        public int PoolingType;
        public int AttentionType;
        public int FlashAttnType;
        public float RopeFreqBase;
        public float RopeFreqScale;
        public float YarnExtFactor;
        public float YarnAttnFactor;
        public float YarnBetaFast;
        public float YarnBetaSlow;
        public uint YarnOrigCtx;
        public float DefragThold;
        public nint CbEval;
        public nint CbEvalUserData;
        public int TypeK;
        public int TypeV;
        public nint AbortCallback;
        public nint AbortCallbackData;
        public byte Embeddings;
        public byte OffloadKqv;
        public byte NoPerf;
        public byte OpOffload;
        public byte SwaFull;
        public byte KvUnified;
        public nint Samplers;
        public nuint NSamplers;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LlamaSamplerChainParams
    {
        public byte NoPerf;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LlamaBatch
    {
        public int NTokens;
        public int* Token;
        public float* Embd;
        public int* Pos;
        public int* NSeqId;
        public int** SeqId;
        public sbyte* Logits;
    }

    [LibraryImport("ggml")]
    internal static partial void ggml_backend_load_all();

    [LibraryImport("ggml", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void ggml_backend_load_all_from_path(string dirPath);

    [LibraryImport(LibraryName)]
    internal static partial void llama_backend_init();

    [LibraryImport(LibraryName)]
    internal static partial void llama_backend_free();

    [LibraryImport(LibraryName)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static partial bool llama_supports_gpu_offload();

    [LibraryImport(LibraryName)]
    internal static partial void llama_log_set(delegate* unmanaged[Cdecl]<int, byte*, nint, void> logCallback, nint userData);

    [LibraryImport(LibraryName)]
    internal static partial LlamaModelParams llama_model_default_params();

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint llama_model_load_from_file(string pathModel, LlamaModelParams modelParams);

    [LibraryImport(LibraryName)]
    internal static partial void llama_model_free(nint model);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_model_get_vocab(nint model);

    [LibraryImport(LibraryName)]
    internal static partial int llama_model_n_embd(nint model);

    [LibraryImport(LibraryName)]
    internal static partial int llama_vocab_eos(nint vocab);

    [LibraryImport(LibraryName)]
    internal static partial int llama_vocab_n_tokens(nint vocab);

    [LibraryImport(LibraryName)]
    internal static partial int llama_tokenize(
        nint vocab,
        byte* text,
        int textLen,
        int* tokens,
        int nTokensMax,
        [MarshalAs(UnmanagedType.I1)] bool addSpecial,
        [MarshalAs(UnmanagedType.I1)] bool parseSpecial);

    [LibraryImport(LibraryName)]
    internal static partial int llama_token_to_piece(
        nint vocab,
        int token,
        byte* buf,
        int length,
        int lstrip,
        [MarshalAs(UnmanagedType.I1)] bool special);

    [LibraryImport(LibraryName)]
    internal static partial LlamaContextParams llama_context_default_params();

    [LibraryImport(LibraryName)]
    internal static partial nint llama_init_from_model(nint model, LlamaContextParams contextParams);

    [LibraryImport(LibraryName)]
    internal static partial void llama_free(nint ctx);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_get_memory(nint ctx);

    [LibraryImport(LibraryName)]
    internal static partial void llama_memory_clear(nint mem, [MarshalAs(UnmanagedType.I1)] bool data);

    [LibraryImport(LibraryName)]
    internal static partial LlamaBatch llama_batch_init(int nTokens, int embd, int nSeqMax);

    [LibraryImport(LibraryName)]
    internal static partial void llama_batch_free(LlamaBatch batch);

    [LibraryImport(LibraryName)]
    internal static partial LlamaBatch llama_batch_get_one(int* tokens, int nTokens);

    [LibraryImport(LibraryName)]
    internal static partial int llama_decode(nint ctx, LlamaBatch batch);

    [LibraryImport(LibraryName)]
    internal static partial float* llama_get_logits_ith(nint ctx, int i);

    [LibraryImport(LibraryName)]
    internal static partial LlamaSamplerChainParams llama_sampler_chain_default_params();

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_chain_init(LlamaSamplerChainParams sparams);

    [LibraryImport(LibraryName)]
    internal static partial void llama_sampler_chain_add(nint chain, nint smpl);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_init_greedy();

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_init_temp(float t);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_init_top_k(int k);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_init_top_p(float p, nuint minKeep);

    [LibraryImport(LibraryName)]
    internal static partial nint llama_sampler_init_dist(uint seed);

    [LibraryImport(LibraryName)]
    internal static partial int llama_sampler_sample(nint smpl, nint ctx, int idx);

    [LibraryImport(LibraryName)]
    internal static partial void llama_sampler_free(nint smpl);

    private static bool _backendReady;
    private static bool _verboseLog;
    private static readonly object InitSync = new();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SilentLogCallback(int level, byte* text, nint userData)
    {
        if ((_verboseLog || level == 4) && text != null)
        {
            var msg = Marshal.PtrToStringUTF8((nint)text);
            if (!string.IsNullOrEmpty(msg))
                Console.Error.Write(msg);
        }
    }

    internal static void EnsureBackendInitialized()
    {
        lock (InitSync)
        {
            if (_backendReady) return;
            _verboseLog = Environment.GetEnvironmentVariable("LOCALTYPELESS_LLAMA_LOG") == "1";
            NativeRuntimeLoader.Initialize();
            var llamaPath = NativeRuntimeLoader.FindLibrary("llama.dll");
            var llamaDir = llamaPath is not null ? Path.GetDirectoryName(llamaPath) : null;
            var prevDir = Directory.GetCurrentDirectory();
            try
            {
                if (!string.IsNullOrEmpty(llamaDir))
                    Directory.SetCurrentDirectory(llamaDir);
                llama_log_set(&SilentLogCallback, nint.Zero);
                ggml_backend_load_all();
                llama_backend_init();
                _ = llama_supports_gpu_offload();
            }
            finally
            {
                try { Directory.SetCurrentDirectory(prevDir); } catch { }
            }
            _backendReady = true;
        }
    }
}

internal sealed unsafe class NativeLlamaSession : IDisposable
{
    private readonly string _ggufPath;
    private readonly int _nCtx;
    private readonly int _nBatch;
    private readonly int _nUbatch;
    private readonly int? _nThreads;
    private bool _vulkanRecoveryAttempted;
    private bool _cpuFallbackAttempted;

    public nint Model { get; private set; }
    public nint Vocab { get; private set; }
    public nint Context { get; private set; }
    public int EmbeddingDim { get; private set; }
    public int EosToken { get; private set; }
    public int VocabSize { get; private set; }
    public bool RequestedGpu { get; }
    public bool UsingGpu { get; private set; }
    public string? FallbackReason { get; private set; }

    public NativeLlamaSession(string ggufPath, bool useGpu, int nCtx, int nBatch, int nUbatch = 512, int? nThreads = null)
    {
        _ggufPath = ggufPath;
        _nCtx = nCtx;
        _nBatch = nBatch;
        _nUbatch = nUbatch;
        _nThreads = nThreads;
        RequestedGpu = useGpu;

        LlamaNative.EnsureBackendInitialized();
        LoadInternal(useGpu);
    }

    private void LoadInternal(bool useGpu, bool allowCpuFallback = true)
    {
        var supportsGpu = LlamaNative.llama_supports_gpu_offload();
        var gpuAvailable = useGpu && supportsGpu;
        if (useGpu && !supportsGpu)
            FallbackReason ??= "Vulkan GPU offload unavailable";

        var mparams = LlamaNative.llama_model_default_params();
        mparams.NGpuLayers = gpuAvailable ? -1 : 0;
        mparams.UseMmap = 1;

        nint nullDevice = nint.Zero;
        if (!gpuAvailable)
            mparams.Devices = (nint)(&nullDevice);

        var model = LlamaNative.llama_model_load_from_file(_ggufPath, mparams);
        if (model == nint.Zero && gpuAvailable && allowCpuFallback)
        {
            gpuAvailable = false;
            FallbackReason ??= "Vulkan GGUF model load failed";
            mparams.NGpuLayers = 0;
            mparams.Devices = (nint)(&nullDevice);
            model = LlamaNative.llama_model_load_from_file(_ggufPath, mparams);
        }
        if (model == nint.Zero)
            throw new InvalidOperationException($"Failed to load GGUF model: {_ggufPath}");

        Model = model;
        UsingGpu = gpuAvailable;
        Vocab = LlamaNative.llama_model_get_vocab(Model);
        EmbeddingDim = LlamaNative.llama_model_n_embd(Model);
        EosToken = LlamaNative.llama_vocab_eos(Vocab);
        VocabSize = LlamaNative.llama_vocab_n_tokens(Vocab);

        var cparams = LlamaNative.llama_context_default_params();
        cparams.NCtx = (uint)Math.Max(512, _nCtx);
        cparams.NBatch = (uint)Math.Max(512, _nBatch);
        cparams.NUbatch = (uint)Math.Max(128, Math.Min(_nUbatch, _nBatch));
        cparams.NSeqMax = 1;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);
        cparams.NThreads = _nThreads is > 0 ? _nThreads.Value : Math.Max(1, cpuCount / 2);
        cparams.NThreadsBatch = _nThreads is > 0 ? _nThreads.Value : cpuCount;
        cparams.PoolingType = 0;
        cparams.FlashAttnType = 1;
        cparams.OffloadKqv = 1;
        cparams.Embeddings = 0;
        cparams.NoPerf = 1;

        Context = LlamaNative.llama_init_from_model(Model, cparams);
        if (Context == nint.Zero)
        {
            LlamaNative.llama_model_free(Model);
            Model = nint.Zero;
            if (gpuAvailable && allowCpuFallback)
            {
                FallbackReason ??= "Vulkan llama context init failed";
                LoadInternal(useGpu: false, allowCpuFallback: false);
                return;
            }
            throw new InvalidOperationException($"Failed to initialize llama context for: {_ggufPath}");
        }
    }

    private void FreeHandles()
    {
        if (Context != nint.Zero)
        {
            LlamaNative.llama_free(Context);
            Context = nint.Zero;
        }
        if (Model != nint.Zero)
        {
            LlamaNative.llama_model_free(Model);
            Model = nint.Zero;
        }
    }

    public bool TryRecoverVulkan()
    {
        if (!UsingGpu || _vulkanRecoveryAttempted) return false;
        _vulkanRecoveryAttempted = true;
        FreeHandles();
        try
        {
            LoadInternal(useGpu: true, allowCpuFallback: false);
        }
        catch
        {
            FreeHandles();
        }
        return UsingGpu && Context != nint.Zero;
    }

    public bool TryFallbackToCpu(string? reason = null)
    {
        if (_cpuFallbackAttempted || (!UsingGpu && Context != nint.Zero)) return false;
        _cpuFallbackAttempted = true;
        FallbackReason = string.IsNullOrWhiteSpace(reason) ? "Vulkan runtime SEHException" : reason;
        FreeHandles();
        LoadInternal(useGpu: false, allowCpuFallback: false);
        return true;
    }

    public int[] Tokenize(string text, bool addSpecial = false, bool parseSpecial = true)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var utf8 = Encoding.UTF8.GetBytes(text);
        var maxTokens = utf8.Length + 32;
        var buf = new int[maxTokens];
        int count;
        fixed (byte* pText = utf8)
        fixed (int* pTok = buf)
        {
            count = LlamaNative.llama_tokenize(Vocab, pText, utf8.Length, pTok, maxTokens, addSpecial, parseSpecial);
            if (count < 0)
            {
                maxTokens = -count + 8;
                buf = new int[maxTokens];
                fixed (int* pTok2 = buf)
                {
                    count = LlamaNative.llama_tokenize(Vocab, pText, utf8.Length, pTok2, maxTokens, addSpecial, parseSpecial);
                }
            }
        }
        return count > 0 ? buf[..count] : [];
    }

    public int TokenToId(string token)
    {
        var ids = Tokenize(token, addSpecial: false, parseSpecial: true);
        return ids.Length > 0 ? ids[0] : -1;
    }

    public byte[] TokenToBytes(int tokenId)
    {
        Span<byte> buf = stackalloc byte[256];
        int n;
        fixed (byte* p = buf)
        {
            n = LlamaNative.llama_token_to_piece(Vocab, tokenId, p, buf.Length, 0, true);
        }
        return n > 0 ? buf[..n].ToArray() : [];
    }

    public void ClearKvCache()
    {
        var mem = LlamaNative.llama_get_memory(Context);
        LlamaNative.llama_memory_clear(mem, true);
    }

    public void DecodeEmbeddings(float[] flatEmbeddings, int nTokens, int[]? positions = null, int[]? logitsIndices = null)
    {
        var capacity = Math.Max(positions is not null ? Math.Max(positions.Length, nTokens) : nTokens, 2048);
        var batch = LlamaNative.llama_batch_init(capacity, EmbeddingDim, 1);
        try
        {
            var bytes = (nuint)(nTokens * EmbeddingDim * sizeof(float));
            fixed (float* pEmbd = flatEmbeddings)
            {
                Buffer.MemoryCopy(pEmbd, batch.Embd, bytes, bytes);
            }

            if (positions is not null)
            {
                var posBytes = (nuint)(positions.Length * sizeof(int));
                fixed (int* pPos = positions)
                {
                    Buffer.MemoryCopy(pPos, batch.Pos, posBytes, posBytes);
                }
            }
            else
            {
                for (var i = 0; i < nTokens; i++)
                    batch.Pos[i] = i;
            }

            batch.NTokens = nTokens;
            for (var i = 0; i < nTokens; i++)
            {
                batch.NSeqId[i] = 1;
                batch.SeqId[i][0] = 0;
                batch.Logits[i] = 0;
            }

            if (logitsIndices is not null)
            {
                foreach (var idx in logitsIndices)
                {
                    if ((uint)idx < (uint)nTokens)
                        batch.Logits[idx] = 1;
                }
            }
            else if (nTokens > 0)
            {
                batch.Logits[nTokens - 1] = 1;
            }

            var rc = LlamaNative.llama_decode(Context, batch);
            if (rc != 0)
                throw new InvalidOperationException($"llama_decode (prefill) failed with code {rc}.");
        }
        finally
        {
            LlamaNative.llama_batch_free(batch);
        }
    }

    public int DecodeSingleToken(int tokenId)
    {
        var tok = tokenId;
        var batch = LlamaNative.llama_batch_get_one(&tok, 1);
        return LlamaNative.llama_decode(Context, batch);
    }

    public ReadOnlySpan<float> GetLogitsIth(int index)
    {
        var ptr = LlamaNative.llama_get_logits_ith(Context, index);
        return ptr == null ? ReadOnlySpan<float>.Empty : new ReadOnlySpan<float>(ptr, VocabSize);
    }

    public nint CreateSampler(float temperature, uint seed, int topK = 50, float topP = 1.0f)
    {
        var sp = LlamaNative.llama_sampler_chain_default_params();
        sp.NoPerf = 1;
        var chain = LlamaNative.llama_sampler_chain_init(sp);
        if (temperature <= 0.001f)
        {
            LlamaNative.llama_sampler_chain_add(chain, LlamaNative.llama_sampler_init_greedy());
        }
        else
        {
            if (topK > 0)
                LlamaNative.llama_sampler_chain_add(chain, LlamaNative.llama_sampler_init_top_k(topK));
            if (topP < 1.0f)
                LlamaNative.llama_sampler_chain_add(chain, LlamaNative.llama_sampler_init_top_p(topP, 1));
            LlamaNative.llama_sampler_chain_add(chain, LlamaNative.llama_sampler_init_temp(temperature));
            LlamaNative.llama_sampler_chain_add(chain, LlamaNative.llama_sampler_init_dist(seed));
        }
        return chain;
    }

    public void Dispose() => FreeHandles();
}
