using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpenTypeless.Core;

namespace OpenTypeless.Speech;

public sealed record SpeechRuntimeReport(string ModelId, string Backend, bool UsedAccelerationFallback);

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
    private readonly string _runtimeDirectory = Path.GetFullPath(
        runtimeDirectory ?? Path.Combine(PortableResources.DirectoryPath, "SpeechRuntime"));
    private Process? _worker;
    private WorkerConfiguration? _configuration;
    private readonly Queue<string> _diagnostics = new();
    private int _disposed;

    public SpeechRuntimeReport? LastRuntime { get; private set; }
    public string? RuntimeName => LastRuntime?.Backend;
    public bool LastUsedAccelerationFallback => LastRuntime?.UsedAccelerationFallback == true;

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
        var maximum = engine.Model.Engine == "qwen_asr" ? settings.QwenSegmentSeconds * SampleRate : MaxSamples;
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

    private static IReadOnlyList<SpeechToken> ConvertTokens(WorkerToken[]? tokens, double duration, TimeSpan offset)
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

    private async Task<WorkerResponse> RequestAsync(EngineSettings engine, SpeechTask task,
        CancellationToken cancellationToken, string? language = null, string[]? hotwords = null,
        ReadOnlyMemory<float> samples = default, bool prepare = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var (settings, model, provider, useGpu) = engine;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = operation.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var (workerOptions, revision) = await models.GetWorkerOptionsAsync(model, settings, task, token).ConfigureAwait(false);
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
                AlignmentDecoderBackend.Vulkan => true,
                _ => useGpu
            };
            if (workerOptions.ContainsKey("alignerModelDirectory"))
            {
                workerOptions["alignerOnnxProvider"] = alignerProvider;
                workerOptions["alignerUseGpu"] = alignerUseGpu;
                workerOptions["alignerNCtx"] = settings.AlignerContextLength;
                workerOptions["alignerDmlPadTo"] = settings.AlignerDirectMlPaddingSeconds;
                workerOptions["alignerIdleSeconds"] = settings.AlignerIdleSeconds;
            }
            var configuration = new WorkerConfiguration(model.Id, revision, provider, useGpu,
                JsonSerializer.Serialize(initializationOptions));
            if (_worker is null || _worker.HasExited || configuration != _configuration)
            {
                StopWorker();
                _worker = StartWorker();
                _configuration = configuration;
            }
            foreach (var option in initializationOptions)
            {
                workerOptions.Add(option.Key, option.Value);
            }

            var payload = JsonSerializer.Serialize(new
            {
                operation = prepare ? "prepare" : "recognize",
                engine = model.Engine,
                modelRoot = models.RootPath,
                onnxProvider = provider,
                useGpu,
                language = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim(),
                hotwords = hotwords ?? [],
                task = task == SpeechTask.File ? "file" : "dictation",
                audio = prepare ? null : Convert.ToBase64String(MemoryMarshal.AsBytes(samples.Span)),
                options = workerOptions
            });
            var worker = _worker;
            string response;
            try
            {
                await worker.StandardInput.WriteLineAsync(payload.AsMemory(), token).WaitAsync(token).ConfigureAwait(false);
                await worker.StandardInput.FlushAsync(token).WaitAsync(token).ConfigureAwait(false);
                response = await worker.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(token).ConfigureAwait(false)
                    ?? throw new EndOfStreamException(L10n.Get("Core.WorkerNoResponse"));
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
            {
                StopWorker();
                token.ThrowIfCancellationRequested();
                var detail = GetDiagnostics();
                throw new SpeechRuntimeUnavailableException(new IOException(
                    string.IsNullOrWhiteSpace(detail) ? exception.Message : detail, exception));
            }

            token.ThrowIfCancellationRequested();
            WorkerResponse reply;
            try
            {
                reply = JsonSerializer.Deserialize<WorkerResponse>(response, JsonSerializerOptions.Web)
                    ?? throw new JsonException(L10n.Get("Core.WorkerEmptyResponse"));
            }
            catch (JsonException exception)
            {
                StopWorker();
                throw new SpeechRuntimeUnavailableException(exception);
            }

            if (!string.IsNullOrWhiteSpace(reply.Error))
            {
                StopWorker();
                throw new InvalidOperationException(L10n.Get("Core.SpeechRecognitionError", reply.Error));
            }
            if (reply.Backend is { } backend)
            {
                var fallback = UsedAccelerationFallback(backend, provider, useGpu);
                if (reply.AlignerBackend is { } alignerBackend)
                {
                    fallback |= UsedAccelerationFallback(alignerBackend, alignerProvider, alignerUseGpu);
                    backend += $" + Qwen3-ForcedAligner ({alignerBackend})";
                }
                LastRuntime = new(model.Id, backend, fallback);
            }
            return reply;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool UsedAccelerationFallback(string backend, string provider, bool useGpu) =>
        provider == "DML" && (!backend.Contains("DirectML", StringComparison.Ordinal) ||
            backend.Contains("+CPU", StringComparison.Ordinal) || backend.Contains("(CPU", StringComparison.Ordinal) ||
            backend.StartsWith("CPU", StringComparison.Ordinal)) ||
        useGpu && !backend.Contains("Vulkan", StringComparison.Ordinal);

    private Process StartWorker()
    {
        var executable = Path.Combine(_runtimeDirectory, "python.exe");
        var workerScript = Path.Combine(_runtimeDirectory, "worker.py");
        if (!File.Exists(executable) || !File.Exists(workerScript))
        {
            throw new SpeechRuntimeUnavailableException(
                new FileNotFoundException(L10n.Get("Core.MissingSpeechRuntime", _runtimeDirectory)));
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = _runtimeDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };
        startInfo.ArgumentList.Add(workerScript);
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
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
                    {
                        _diagnostics.Dequeue();
                    }
                    _diagnostics.Enqueue(e.Data);
                }
            }
        };

        var started = false;
        try
        {
            started = process.Start();
            if (!started)
            {
                throw new InvalidOperationException(L10n.Get("Core.WorkerStartFailed"));
            }
            process.BeginErrorReadLine();
            return process;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            if (started)
            {
                FfmpegTools.Terminate(process);
            }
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
        {
            return;
        }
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
    private sealed record WorkerResponse(WorkerSegment[]? Segments, string? Backend, string? AlignerBackend, string? Error);
    private sealed record WorkerSegment(double Start, double End, string Text, WorkerToken[]? Tokens);
    private sealed record WorkerToken(double Start, double End, string Text);
}
