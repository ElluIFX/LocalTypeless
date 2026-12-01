using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LocalTypeless.Core;
using LocalTypeless.Speech.Native;

namespace LocalTypeless.Speech;

public sealed record SpeechRuntimeReport(
    string ModelId,
    string Backend,
    bool UsedAccelerationFallback,
    string? RequestedBackend = null,
    string? FallbackReason = null,
    NativeInferenceTrace? Trace = null);

public sealed class ConfigurableSpeechRecognizer(
    SpeechModelStore models,
    Func<LocalSpeechSettings> getSettings,
    string? runtimeDirectory = null) : ISpeechRecognizer, IDisposable
{
    private const int SampleRate = 16000;
    private const int MaxSamples = 24 * SampleRate;
    private const int WorkerExitTimeoutMilliseconds = 3000;
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly SemaphoreSlim _gate = new(1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly string? _customRuntimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
        ? null
        : Path.GetFullPath(runtimeDirectory);
    private Process? _worker;
    private WorkerConfiguration? _configuration;
    private readonly Queue<string> _diagnostics = new();
    private int _disposed;

    public SpeechRuntimeReport? LastRuntime { get; private set; }
    public string? RuntimeName => LastRuntime?.Backend;
    public bool LastUsedAccelerationFallback => LastRuntime?.UsedAccelerationFallback == true;
    public event Action<string, string>? TraceLogged;

    public static bool IsNativeRuntimeAvailable(string? customRuntimeDirectory = null)
    {
        if (ResolveWorkerExecutable().Executable is null)
            return false;

        foreach (var dir in EnumerateRuntimeDirectories(customRuntimeDirectory))
        {
            if (File.Exists(Path.Combine(dir, "onnxruntime.dll")) &&
                File.Exists(Path.Combine(dir, "llama.dll")) &&
                File.Exists(Path.Combine(dir, "sherpa-onnx-c-api.dll")))
            {
                return true;
            }
            if (File.Exists(Path.Combine(dir, "packages", "onnxruntime", "capi", "onnxruntime.dll")) &&
                File.Exists(Path.Combine(dir, "core", "server", "engines", "llama", "bin", "llama.dll")))
            {
                return true;
            }
        }
        return false;
    }

    public async Task PrepareAsync(LocalSpeechSettings settings, CancellationToken cancellationToken = default) =>
        await RequestAsync(ResolveSettings(settings), SpeechTask.Dictation, cancellationToken, prepare: true)
            .ConfigureAwait(false);

    public Task ReleaseAsync(CancellationToken cancellationToken = default) => ReleaseAsync(null, cancellationToken);

    public async Task ReleaseAsync(Predicate<string>? matchesModel, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        await _gate.WaitAsync(operation.Token).ConfigureAwait(false);
        try
        {
            operation.Token.ThrowIfCancellationRequested();
            if (matchesModel is not null && (_configuration is null || !matchesModel(_configuration.ModelId))) return;
            await Task.Run(StopWorker).ConfigureAwait(false);
            LastRuntime = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<SpeechSegment> RecognizeAsync(
        ReadOnlyMemory<float> mono16Khz,
        SpeechOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var settings = options.Settings ?? getSettings() ?? new LocalSpeechSettings();
        var engine = ResolveSettings(settings);
        var maximum = GetMaximumWindowSamples(settings, engine.Model);
        var language = string.Equals(options.Language, "auto", StringComparison.OrdinalIgnoreCase)
            ? settings.Language : options.Language;
        var hotwords = options.PreferredTerms?.Where(term => !string.IsNullOrWhiteSpace(term))
            .Select(term => term.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var offset = 0;
        cancellationToken.ThrowIfCancellationRequested();
        while (offset < mono16Khz.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = mono16Khz[offset..];
            var count = SpeechWindow.Split(remaining.Span, maximum);
            var samples = remaining[..count];
            if (SpeechWindow.HasSignal(samples.Span))
            {
                var startOffset = TimeSpan.FromSeconds((double)offset / SampleRate);
                var duration = (double)count / SampleRate;
                var reply = await RequestAsync(engine, options.Task, cancellationToken, language,
                    hotwords, samples).ConfigureAwait(false);
                var segments = reply.Segments ?? throw new InvalidDataException(L10n.Get("Core.WorkerMissingSegments"));
                foreach (var segment in segments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (double.IsFinite(segment.Start) && double.IsFinite(segment.End) && !string.IsNullOrWhiteSpace(segment.Text))
                    {
                        var start = Math.Clamp(segment.Start, 0, duration);
                        var end = Math.Clamp(segment.End, 0, duration);
                        if (end > start)
                        {
                            yield return new SpeechSegment(startOffset + TimeSpan.FromSeconds(start),
                                startOffset + TimeSpan.FromSeconds(end), segment.Text.Trim())
                            {
                                Tokens = ConvertTokens(segment.Tokens, duration, startOffset)
                            };
                        }
                    }
                }
            }
            offset += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static int GetMaximumWindowSamples(LocalSpeechSettings settings, SpeechModelDefinition? model = null) =>
        (model ?? SpeechModelStore.GetModel(settings.ModelId)).Engine == "qwen_asr"
            ? settings.QwenSegmentSeconds * SampleRate : MaxSamples;

    private static IReadOnlyList<SpeechToken> ConvertTokens(NativeWorkerToken[]? tokens, double duration, TimeSpan offset)
    {
        if (tokens is null) return [];
        var output = new List<SpeechToken>(tokens.Length);
        foreach (var token in tokens)
        {
            if (!double.IsFinite(token.Start) || !double.IsFinite(token.End) ||
                token.End < token.Start || string.IsNullOrWhiteSpace(token.Text)) continue;
            output.Add(new SpeechToken(offset + TimeSpan.FromSeconds(Math.Clamp(token.Start, 0, duration)),
                offset + TimeSpan.FromSeconds(Math.Clamp(token.End, 0, duration)), token.Text));
        }
        return output;
    }

    private static EngineSettings ResolveSettings(LocalSpeechSettings settings)
    {
        settings.ValidateEngineOptions();
        var model = SpeechModelStore.GetModel(settings.ModelId);
        var provider = settings.OnnxProvider?.ToUpperInvariant() switch
        {
            "CPU" => "CPU",
            "DML" => model.Engine == "paraformer" ? "CPU" : "DML",
            _ => throw new ArgumentException(L10n.Get("Core.UnknownOnnxProvider", settings.OnnxProvider))
        };
        var useGpu = settings.UseGpu && model.Engine is "qwen_asr" or "fun_asr_nano";
        return new(settings, model, provider, useGpu);
    }

    private async Task<NativeWorkerResponse> RequestAsync(EngineSettings engine, SpeechTask task,
        CancellationToken cancellationToken, string? language = null, string[]? hotwords = null,
        ReadOnlyMemory<float> samples = default, bool prepare = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var (settings, model, provider, requestedUseGpu) = engine;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = operation.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var (baseWorkerOptions, revision) = await models.GetWorkerOptionsAsync(model, settings, task, token).ConfigureAwait(false);
            var effectiveUseGpu = requestedUseGpu;
            string? hostFallbackReason = null;
            var expectedRequestedBackend = FormatRequestedBackend(model.Engine, provider, requestedUseGpu);

            for (var gpuAttempt = 0; gpuAttempt < 2; gpuAttempt++)
            {
                var workerOptions = new Dictionary<string, object>(baseWorkerOptions);
                var initializationOptions = new Dictionary<string, object>();
                switch (model.Engine)
                {
                    case "qwen_asr":
                        initializationOptions["nCtx"] = settings.QwenContextLength;
                        initializationOptions["chunkSize"] = settings.QwenSegmentSeconds;
                        initializationOptions["dmlPadTo"] = settings.QwenDirectMlPaddingSeconds;
                        initializationOptions["vulkanForceFp32"] = settings.QwenVulkanForceFp32;
                        workerOptions["temperature"] = double.IsFinite(settings.Temperature)
                            ? Math.Clamp(settings.Temperature, 0, 2) : 0.4;
                        break;
                    case "fun_asr_nano":
                        initializationOptions["similarThreshold"] = settings.FunHotwordSimilarity;
                        initializationOptions["maxHotwords"] = settings.FunMaxHotwords;
                        initializationOptions["nPredict"] = settings.FunTokenLimit;
                        if (settings.FunDecoderThreads > 0) initializationOptions["nThreads"] = settings.FunDecoderThreads;
                        initializationOptions["dmlPadTo"] = settings.FunDirectMlPaddingSeconds;
                        initializationOptions["vulkanForceFp32"] = settings.FunVulkanForceFp32;
                        initializationOptions["enableCtc"] = settings.FunUseCtc;
                        break;
                    case "sensevoice":
                        initializationOptions["topK"] = settings.SenseVoiceCandidateCount;
                        initializationOptions["dmlPadTo"] = settings.SenseVoiceDirectMlPaddingSeconds;
                        workerOptions["itn"] = settings.InverseTextNormalization;
                        break;
                    case "paraformer":
                        initializationOptions["numThreads"] = settings.ParaformerCpuThreads;
                        break;
                }

                var alignerProvider = settings.AlignerEncoder switch
                {
                    AlignmentEncoderBackend.Cpu => "CPU",
                    AlignmentEncoderBackend.DirectMl => "DML",
                    _ => provider
                };
                var alignerUseGpu = settings.AlignerDecoder switch
                {
                    AlignmentDecoderBackend.Cpu => false,
                    AlignmentDecoderBackend.Vulkan => effectiveUseGpu,
                    _ => effectiveUseGpu
                };
                if (workerOptions.ContainsKey("alignerModelDirectory"))
                {
                    workerOptions["alignerOnnxProvider"] = alignerProvider;
                    workerOptions["alignerUseGpu"] = alignerUseGpu;
                    workerOptions["alignerNCtx"] = settings.AlignerContextLength;
                    workerOptions["alignerDmlPadTo"] = settings.AlignerDirectMlPaddingSeconds;
                    workerOptions["alignerIdleSeconds"] = settings.AlignerIdleSeconds;
                }

                var configuration = new WorkerConfiguration(model.Id, revision, provider, effectiveUseGpu,
                    JsonSerializer.Serialize(initializationOptions));
                if (_worker is null || _worker.HasExited || configuration != _configuration)
                {
                    StopWorker();
                    _worker = StartWorker();
                    _configuration = configuration;
                }
                foreach (var option in initializationOptions)
                    workerOptions[option.Key] = option.Value;

                var jsonOptions = new Dictionary<string, JsonElement>(workerOptions.Count);
                foreach (var kv in workerOptions)
                    jsonOptions[kv.Key] = JsonSerializer.SerializeToElement(kv.Value);

                var request = new NativeWorkerRequest(
                    prepare ? "prepare" : "recognize",
                    model.Engine,
                    models.RootPath,
                    provider,
                    effectiveUseGpu,
                    string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim(),
                    hotwords ?? [],
                    task == SpeechTask.File ? "file" : "dictation",
                    jsonOptions);

                var worker = _worker;
                NativeWorkerResponse reply;
                try
                {
                    await NativeWorkerProtocol.WriteRequestAsync(
                        worker.StandardInput.BaseStream,
                        request,
                        prepare ? ReadOnlyMemory<float>.Empty : samples,
                        token).ConfigureAwait(false);
                    reply = await NativeWorkerProtocol.ReadResponseAsync(
                        worker.StandardOutput.BaseStream,
                        token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException or JsonException)
                {
                    StopWorker();
                    token.ThrowIfCancellationRequested();
                    if (effectiveUseGpu && gpuAttempt == 0)
                    {
                        hostFallbackReason = $"Worker crashed on GPU ({exception.GetType().Name})";
                        TraceLogged?.Invoke("speech.fallback",
                            $"engine={model.Engine} requested={expectedRequestedBackend} retry=CPU reason={hostFallbackReason}");
                        effectiveUseGpu = false;
                        continue;
                    }
                    var detail = GetDiagnostics();
                    throw new SpeechRuntimeUnavailableException(new IOException(
                        string.IsNullOrWhiteSpace(detail) ? exception.Message : detail, exception));
                }

                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(reply.Error))
                {
                    StopWorker();
                    if (effectiveUseGpu && gpuAttempt == 0 &&
                        (reply.Error.Contains("SEHException", StringComparison.OrdinalIgnoreCase) ||
                         reply.Error.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)))
                    {
                        hostFallbackReason = "Worker GPU error (SEHException/Vulkan)";
                        TraceLogged?.Invoke("speech.fallback",
                            $"engine={model.Engine} requested={expectedRequestedBackend} retry=CPU reason={hostFallbackReason}");
                        effectiveUseGpu = false;
                        continue;
                    }
                    throw new InvalidOperationException(L10n.Get("Core.SpeechRecognitionError", reply.Error));
                }

                if (reply.Backend is { } backend)
                {
                    var trace = reply.Trace;
                    var actualBackend = trace?.ActualBackend ?? backend;
                    var requestedBackend = hostFallbackReason is not null
                        ? expectedRequestedBackend
                        : (trace?.RequestedBackend ?? expectedRequestedBackend);
                    var fallbackReason = hostFallbackReason is not null && trace?.FallbackReason is not null
                        ? $"{hostFallbackReason}; {trace.FallbackReason}"
                        : hostFallbackReason ?? trace?.FallbackReason;
                    var fallback = hostFallbackReason is not null
                        || trace?.FallbackOccurred == true
                        || UsedAccelerationFallback(actualBackend, provider, requestedUseGpu);

                    if (reply.AlignerBackend is { } alignerBackend)
                    {
                        fallback |= UsedAccelerationFallback(alignerBackend, alignerProvider, requestedUseGpu);
                        backend += $" + Qwen3-ForcedAligner ({alignerBackend})";
                    }

                    if (trace is not null)
                    {
                        trace = trace with
                        {
                            RequestedBackend = requestedBackend,
                            ActualBackend = actualBackend,
                            FallbackOccurred = fallback,
                            FallbackReason = fallbackReason
                        };
                    }
                    else
                    {
                        trace = new NativeInferenceTrace(requestedBackend, actualBackend, fallback, fallbackReason, 0, 0);
                    }

                    LastRuntime = new(model.Id, backend, fallback, requestedBackend, fallbackReason, trace);
                    var op = prepare ? "prepare" : "recognize";
                    TraceLogged?.Invoke("speech.trace",
                        $"op={op} engine={model.Engine} requested={requestedBackend} actual={actualBackend} fallback={fallback} encodeMs={trace.EncodeMs} decodeMs={trace.DecodeMs} alignMs={trace.AlignMs}");
                    if (fallback)
                    {
                        TraceLogged?.Invoke("speech.fallback",
                            $"op={op} engine={model.Engine} requested={requestedBackend} actual={actualBackend} reason={fallbackReason ?? "backend mismatch"}");
                    }
                }
                return reply;
            }

            throw new SpeechRuntimeUnavailableException(new IOException(L10n.Get("Core.WorkerNoResponse")));
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string FormatRequestedBackend(string engine, string provider, bool useGpu)
    {
        var enc = provider == "DML" ? "DirectML" : "CPU";
        return engine switch
        {
            "qwen_asr" => $"qwen_asr ({enc} + {(useGpu ? "Vulkan" : "CPU GGUF")})",
            "fun_asr_nano" => $"fun_asr_nano ({enc} + {(useGpu ? "Vulkan" : "CPU")})",
            "sensevoice" => $"sensevoice ({enc})",
            "paraformer" => "paraformer (CPU)",
            _ => $"{engine} ({enc})"
        };
    }

    private static bool UsedAccelerationFallback(string backend, string provider, bool useGpu) =>
        provider == "DML" && (!backend.Contains("DirectML", StringComparison.Ordinal) ||
            backend.Contains("+CPU", StringComparison.Ordinal) || backend.Contains("(CPU", StringComparison.Ordinal) ||
            backend.StartsWith("CPU", StringComparison.Ordinal)) ||
        useGpu && !backend.Contains("Vulkan", StringComparison.Ordinal);

    private static (string? Executable, string[] PrefixArgs) ResolveWorkerExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var speechHostExe = Path.Combine(baseDir, "LocalTypeless.SpeechHost.exe");
        if (File.Exists(speechHostExe))
            return (speechHostExe, []);

        var speechHostDll = Path.Combine(baseDir, "LocalTypeless.SpeechHost.dll");
        if (File.Exists(speechHostDll))
            return ("dotnet.exe", [speechHostDll]);

        var currentExe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(currentExe) && File.Exists(currentExe))
        {
            if (Path.GetFileNameWithoutExtension(currentExe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var entryAsm = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrEmpty(entryAsm))
                    return (currentExe, [entryAsm, "--speech-worker"]);
            }
            return (currentExe, ["--speech-worker"]);
        }

        return (null, []);
    }

    private static IEnumerable<string> EnumerateRuntimeDirectories(string? customRuntimeDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customRuntimeDirectory) && Directory.Exists(customRuntimeDirectory))
            yield return Path.GetFullPath(customRuntimeDirectory);
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory) && Directory.Exists(AppContext.BaseDirectory))
            yield return Path.GetFullPath(AppContext.BaseDirectory);
        var nativeDir = Path.Combine(PortableResources.DirectoryPath, "NativeRuntime");
        if (Directory.Exists(nativeDir))
            yield return nativeDir;
        var legacyDir = Path.Combine(PortableResources.DirectoryPath, "SpeechRuntime");
        if (Directory.Exists(legacyDir))
            yield return legacyDir;
    }

    private Process StartWorker()
    {
        var (executable, prefixArgs) = ResolveWorkerExecutable();
        if (executable is null)
        {
            throw new SpeechRuntimeUnavailableException(
                new FileNotFoundException(L10n.Get("Core.MissingSpeechRuntime", AppContext.BaseDirectory)));
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Utf8
        };
        foreach (var arg in prefixArgs)
            startInfo.ArgumentList.Add(arg);

        if (!string.IsNullOrWhiteSpace(_customRuntimeDirectory))
        {
            startInfo.ArgumentList.Add("--runtime-dir");
            startInfo.ArgumentList.Add(_customRuntimeDirectory);
        }

        lock (_diagnostics)
        {
            _diagnostics.Clear();
        }
        var process = new Process { StartInfo = startInfo };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                lock (_diagnostics)
                {
                    if (_diagnostics.Count == 16)
                        _diagnostics.Dequeue();
                    _diagnostics.Enqueue(e.Data);
                }
            }
        };

        var started = false;
        try
        {
            started = process.Start();
            if (!started)
                throw new InvalidOperationException(L10n.Get("Core.WorkerStartFailed"));
            process.BeginErrorReadLine();
            return process;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            if (started)
                FfmpegTools.Terminate(process);
            process.Dispose();
            throw new SpeechRuntimeUnavailableException(exception);
        }
    }

    private string GetDiagnostics()
    {
        lock (_diagnostics)
        {
            return string.Join(Environment.NewLine, _diagnostics);
        }
    }

    private void StopWorker()
    {
        if (_worker is { } worker)
        {
            _worker = null;
            _configuration = null;
            try
            {
                FfmpegTools.Terminate(worker);
                worker.WaitForExit(WorkerExitTimeoutMilliseconds);
            }
            finally
            {
                worker.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _shutdown.Cancel();
        _gate.Wait();
        try
        {
            StopWorker();
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record EngineSettings(LocalSpeechSettings Settings, SpeechModelDefinition Model, string Provider, bool UseGpu);
    private sealed record WorkerConfiguration(string ModelId, string Revision, string Provider, bool UseGpu, string InitializationOptions);
}
