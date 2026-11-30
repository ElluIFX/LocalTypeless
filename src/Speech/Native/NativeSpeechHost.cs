using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace LocalTypeless.Speech.Native;

public static partial class NativeSpeechHost
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint DuplicateSameAccess = 0x00000002;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int nStdHandle, nint hHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        nint hSourceProcessHandle, nint hSourceHandle,
        nint hTargetProcessHandle, out nint lpTargetHandle,
        uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwOptions);

    [LibraryImport("ucrtbase.dll", EntryPoint = "_dup2")]
    private static partial int CrtDup2(int fd1, int fd2);

    private static Stream DetachProtocolStdout()
    {
        var origOut = GetStdHandle(StdOutputHandle);
        var errHandle = GetStdHandle(StdErrorHandle);
        var proc = GetCurrentProcess();
        if (origOut != nint.Zero && origOut != -1 &&
            DuplicateHandle(proc, origOut, proc, out var protoHandle, 0, false, DuplicateSameAccess))
        {
            if (errHandle != nint.Zero && errHandle != -1)
            {
                SetStdHandle(StdOutputHandle, errHandle);
                try { CrtDup2(2, 1); } catch { }
            }
            return new FileStream(new SafeFileHandle(protoHandle, ownsHandle: true), FileAccess.Write, 4096, isAsync: false);
        }
        return Console.OpenStandardOutput();
    }
    public static bool SupportsEngine(string engine) => engine is "paraformer" or "qwen_asr" or "sensevoice";

    public static int RunSpeechWorker(string[] args)
    {
        var customRuntime = ParseRuntimeDir(args);
        NativeRuntimeLoader.Initialize(customRuntime);

        using var input = Console.OpenStandardInput();
        using var output = DetachProtocolStdout();

        IDisposable? activeEngine = null;
        string? activeKey = null;
        string activeBackend = "";

        try
        {
            while (true)
            {
                var frame = NativeWorkerProtocol.ReadRequest(input);
                if (frame is null) break;

                var (request, audio) = frame.Value;
                try
                {
                    var key = $"{request.Engine}|{request.ModelRoot}|{request.OnnxProvider}|{request.UseGpu}";
                    if (activeEngine is null || activeKey != key)
                    {
                        activeEngine?.Dispose();
                        activeEngine = null;
                        (activeEngine, activeBackend) = CreateEngine(request, customRuntime);
                        activeKey = key;
                    }

                    if (string.Equals(request.Operation, "prepare", StringComparison.OrdinalIgnoreCase))
                    {
                        NativeInferenceTrace? prepTrace = null;
                        if (activeEngine is NativeQwenAsrEngine qwenPrepare)
                        {
                            // Prime Vulkan decoder pipelines during prepare, matching Python worker behavior
                            _ = qwenPrepare.Recognize(new float[16000], "dictation", "auto", [], 0.0f);
                            activeBackend = qwenPrepare.Backend;
                            prepTrace = qwenPrepare.LastTrace;
                        }
                        else
                        {
                            prepTrace = BuildEngineTrace(activeEngine);
                        }
                        NativeWorkerProtocol.WriteResponse(output, new NativeWorkerResponse(activeBackend, null, null, null, prepTrace));
                        continue;
                    }

                    var segments = activeEngine switch
                    {
                        NativeParaformerEngine paraformer => paraformer.Recognize(audio, request.Task),
                        NativeQwenAsrEngine qwen => qwen.Recognize(
                            audio,
                            request.Task,
                            request.Language,
                            request.Hotwords ?? [],
                            GetFloatOption(request.Options, "temperature", 0.0f)),
                        NativeSenseVoiceEngine sv => sv.Recognize(
                            audio,
                            request.Task,
                            request.Language,
                            GetBoolOption(request.Options, "itn",
                                GetBoolOption(request.Options, "inverseTextNormalization", true))),
                        NativeFunAsrNanoEngine funAsr => funAsr.Recognize(
                            audio,
                            request.Task,
                            request.Language,
                            request.Hotwords ?? [],
                            GetFloatOption(request.Options, "temperature", 0.3f)),
                        _ => throw new NotSupportedException($"Unsupported native engine: {request.Engine}")
                    };

                    string? alignerBackend = null;
                    switch (activeEngine)
                    {
                        case NativeQwenAsrEngine qwenEng:
                            activeBackend = qwenEng.Backend;
                            alignerBackend = qwenEng.LastAlignerBackend;
                            break;
                        case NativeFunAsrNanoEngine funEng:
                            activeBackend = funEng.Backend;
                            break;
                    }

                    var trace = BuildEngineTrace(activeEngine);
                    NativeWorkerProtocol.WriteResponse(output, new NativeWorkerResponse(activeBackend, segments, null, alignerBackend, trace));
                }
                catch (Exception ex)
                {
                    NativeWorkerProtocol.WriteResponse(output, new NativeWorkerResponse(null, null, ex.ToString()));
                }
            }
            return 0;
        }
        finally
        {
            activeEngine?.Dispose();
        }
    }

    public static int RunAlignerWorker(string[] args)
    {
        var customRuntime = ParseRuntimeDir(args);
        NativeRuntimeLoader.Initialize(customRuntime);

        using var input = Console.OpenStandardInput();
        using var output = DetachProtocolStdout();

        NativeQwenAlignerEngine? aligner = null;
        string? activeKey = null;

        try
        {
            while (true)
            {
                var frame = NativeWorkerProtocol.ReadRequest(input);
                if (frame is null) break;

                var (request, audio) = frame.Value;
                try
                {
                    var dir = GetStringOption(request.Options, "alignerModelDirectory") ?? request.ModelRoot;
                    var nCtx = GetIntOption(request.Options, "alignerNCtx", 3072);
                    var padTo = GetIntOption(request.Options, "alignerDmlPadTo", 30);
                    var key = $"{dir}|{request.OnnxProvider}|{request.UseGpu}|{nCtx}|{padTo}";

                    if (aligner is null || activeKey != key)
                    {
                        aligner?.Dispose();
                        aligner = null;
                        var fe = FindModelFile(dir, "qwen3_aligner_encoder_frontend.int4.onnx", "qwen3_aligner_encoder_frontend*.onnx");
                        var be = FindModelFile(dir, "qwen3_aligner_encoder_backend.int4.onnx", "qwen3_aligner_encoder_backend*.onnx");
                        var gguf = FindModelFile(dir, "qwen3_aligner_llm.q5_k.gguf", "qwen3_aligner_llm*.gguf");
                        aligner = new NativeQwenAlignerEngine(fe, be, gguf, request.OnnxProvider, request.UseGpu, nCtx, padTo);
                        activeKey = key;
                    }

                    var text = GetStringOption(request.Options, "text") ?? "";
                    var tokens = aligner.Align(audio, text);
                    var seg = new NativeWorkerSegment(0, audio.Length / 16000.0, text, tokens);
                    NativeWorkerProtocol.WriteResponse(output, new NativeWorkerResponse(aligner.Backend, [seg], null, null, aligner.LastTrace));
                }
                catch (Exception ex)
                {
                    NativeWorkerProtocol.WriteResponse(output, new NativeWorkerResponse(null, null, ex.ToString()));
                }
            }
            return 0;
        }
        finally
        {
            aligner?.Dispose();
        }
    }

    private static NativeInferenceTrace? BuildEngineTrace(IDisposable? engine) => engine switch
    {
        NativeQwenAsrEngine qwen => qwen.LastTrace ?? new NativeInferenceTrace(
            qwen.RequestedBackend, qwen.Backend,
            !string.Equals(qwen.RequestedBackend, qwen.Backend, StringComparison.Ordinal) || qwen.FallbackReason is not null,
            qwen.FallbackReason, 0, 0),
        NativeFunAsrNanoEngine fun => fun.LastTrace ?? new NativeInferenceTrace(
            fun.RequestedBackend, fun.Backend,
            !string.Equals(fun.RequestedBackend, fun.Backend, StringComparison.Ordinal) || fun.FallbackReason is not null,
            fun.FallbackReason, 0, 0),
        NativeSenseVoiceEngine sv => sv.LastTrace ?? new NativeInferenceTrace(
            sv.RequestedBackend, sv.Backend,
            !string.Equals(sv.RequestedBackend, sv.Backend, StringComparison.Ordinal) || sv.FallbackReason is not null,
            sv.FallbackReason, 0, 0),
        NativeParaformerEngine pf => pf.LastTrace ?? new NativeInferenceTrace(
            pf.RequestedBackend, pf.Backend, false, null, 0, 0),
        _ => null
    };

    private static (IDisposable Engine, string Backend) CreateEngine(NativeWorkerRequest request, string? customRuntime)
    {
        if (GetBoolOption(request.Options, "vulkanForceFp32", false))
            Environment.SetEnvironmentVariable("GGML_VK_DISABLE_F16", "1");

        if (string.Equals(request.Engine, "paraformer", StringComparison.OrdinalIgnoreCase))
        {
            var dir = ResolveDir(request.ModelRoot, GetStringOption(request.Options, "modelDirectory"),
                Path.Combine("Paraformer", "speech_paraformer-large-vad-punc_asr_nat-zh-cn-16k-common-vocab8404-onnx"));
            var modelPath = Path.Combine(dir, "model.onnx");
            var tokensPath = Path.Combine(dir, "tokens.txt");
            var threads = GetIntOption(request.Options, "numThreads",
                GetIntOption(request.Options, "paraformerThreads", 4));
            var puncDir = ResolveDir(request.ModelRoot, GetStringOption(request.Options, "punctuationModelDirectory"),
                Path.Combine("Punct-CT-Transformer", "sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12"));
            var puncModel = Path.Combine(puncDir, "model.onnx");
            var engine = new NativeParaformerEngine(modelPath, tokensPath, threads, puncModel);
            return (engine, engine.Backend);
        }

        if (string.Equals(request.Engine, "qwen_asr", StringComparison.OrdinalIgnoreCase))
        {
            var dir = ResolveDir(request.ModelRoot, GetStringOption(request.Options, "modelDirectory"),
                Path.Combine("Qwen3-ASR", "Qwen3-ASR-1.7B"));
            var fe = FindModelFile(dir, GetStringOption(request.Options, "encoderFrontendFile") ?? "qwen3_asr_encoder_frontend.onnx", "qwen3_asr_encoder_frontend*.onnx");
            var be = FindModelFile(dir, GetStringOption(request.Options, "encoderBackendFile") ?? "qwen3_asr_encoder_backend.onnx", "qwen3_asr_encoder_backend*.onnx");
            var gguf = FindModelFile(dir, GetStringOption(request.Options, "decoderFile") ?? "qwen3_asr_llm.gguf", "qwen3_asr_llm*.gguf");

            var nCtx = GetIntOption(request.Options, "nCtx", 2048);
            var padTo = GetIntOption(request.Options, "dmlPadTo", 30);
            var rawAlignerDir = GetStringOption(request.Options, "alignerModelDirectory");
            var alignerDir = string.IsNullOrWhiteSpace(rawAlignerDir) ? null : ResolveDir(request.ModelRoot, rawAlignerDir, "");
            var alignerProvider = GetStringOption(request.Options, "alignerOnnxProvider") ?? request.OnnxProvider;
            var alignerUseGpu = GetBoolOption(request.Options, "alignerUseGpu", request.UseGpu);
            var alignerNCtx = GetIntOption(request.Options, "alignerNCtx", 3072);
            var alignerPadTo = GetIntOption(request.Options, "alignerDmlPadTo", 30);
            var alignerIdle = GetIntOption(request.Options, "alignerIdleSeconds", 10);

            var engine = new NativeQwenAsrEngine(
                fe, be, gguf, request.OnnxProvider, request.UseGpu, nCtx, padTo,
                alignerDir, alignerProvider, alignerUseGpu, alignerNCtx, alignerPadTo, alignerIdle, customRuntime);
            return (engine, engine.Backend);
        }

        if (string.Equals(request.Engine, "sensevoice", StringComparison.OrdinalIgnoreCase))
        {
            var dir = ResolveDir(request.ModelRoot, GetStringOption(request.Options, "modelDirectory"),
                Path.Combine("SenseVoice-Small", "Sensevoice-Small-ONNX"));
            var enc = FindModelFile(dir, "SenseVoice-Encoder.fp16.onnx", "SenseVoice-Encoder*.onnx");
            var dec = FindModelFile(dir, "SenseVoice-CTC.fp16.onnx", "SenseVoice-CTC*.onnx");
            var tok = FindModelFile(dir, "tokenizer.bpe.model", "tokenizer*.model");
            var padTo = GetIntOption(request.Options, "dmlPadTo", 30);
            var engine = new NativeSenseVoiceEngine(enc, dec, tok, request.OnnxProvider, padTo);
            return (engine, engine.Backend);
        }

        if (string.Equals(request.Engine, "fun_asr_nano", StringComparison.OrdinalIgnoreCase))
        {
            var dir = ResolveDir(request.ModelRoot, GetStringOption(request.Options, "modelDirectory"),
                Path.Combine("Fun-ASR-Nano", "Fun-ASR-Nano-GGUF"));
            var enc = FindModelFile(dir, "Fun-ASR-Nano-Encoder-Adaptor.fp16.onnx", "Fun-ASR-Nano-Encoder-Adaptor*.onnx");
            var ctc = FindModelFile(dir, "Fun-ASR-Nano-CTC.fp16.onnx", "Fun-ASR-Nano-CTC*.onnx");
            var dec = FindModelFile(dir, "Fun-ASR-Nano-Decoder.q5_k.gguf", "Fun-ASR-Nano-Decoder*.gguf");
            var tok = FindModelFile(dir, "tokens.txt", "tokens*.txt");
            var padTo = GetIntOption(request.Options, "dmlPadTo", 30);
            var nPredict = GetIntOption(request.Options, "nPredict", 512);
            var nUbatch = GetIntOption(request.Options, "nUbatch", 512);
            var engine = new NativeFunAsrNanoEngine(enc, ctc, dec, tok, request.OnnxProvider, request.UseGpu, padTo, nPredict, nUbatch);
            return (engine, engine.Backend);
        }

        throw new NotSupportedException($"Native engine '{request.Engine}' is not implemented yet.");
    }

    private static string ResolveDir(string modelRoot, string? configured, string fallbackRelative)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return Path.Combine(modelRoot, fallbackRelative);
        return Path.IsPathRooted(configured) ? configured : Path.Combine(modelRoot, configured);
    }

    private static string FindModelFile(string directory, string exactName, string pattern)
    {
        var exact = Path.Combine(directory, exactName);
        if (File.Exists(exact)) return exact;
        var matches = Directory.GetFiles(directory, pattern).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1) throw new InvalidOperationException($"Multiple files match {pattern} in {directory}");
        throw new FileNotFoundException($"Missing speech model file: {exact}", exact);
    }

    private static string? ParseRuntimeDir(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--runtime-dir")
                return args[i + 1];
        }
        return null;
    }

    private static int GetIntOption(Dictionary<string, JsonElement>? options, string key, int fallback)
    {
        if (options is not null && options.TryGetValue(key, out var elem) && elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out var val))
            return val;
        return fallback;
    }

    private static float GetFloatOption(Dictionary<string, JsonElement>? options, string key, float fallback)
    {
        if (options is not null && options.TryGetValue(key, out var elem) && elem.ValueKind == JsonValueKind.Number && elem.TryGetSingle(out var val))
            return val;
        return fallback;
    }

    private static bool GetBoolOption(Dictionary<string, JsonElement>? options, string key, bool fallback)
    {
        if (options is not null && options.TryGetValue(key, out var elem) && elem.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return elem.GetBoolean();
        return fallback;
    }

    private static string? GetStringOption(Dictionary<string, JsonElement>? options, string key)
    {
        if (options is not null && options.TryGetValue(key, out var elem) && elem.ValueKind == JsonValueKind.String)
            return elem.GetString();
        return null;
    }
}
