using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WebRtcVadSharp;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeQwenAsrEngine : IDisposable
{
    private const string TranscriptTag = "<asr_text>";
    private const string HotwordHeading = "Technical terms";

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh"] = "Chinese",
        ["chinese"] = "Chinese",
        ["en"] = "English",
        ["english"] = "English",
        ["ja"] = "Japanese",
        ["japanese"] = "Japanese",
        ["ko"] = "Korean",
        ["korean"] = "Korean",
        ["yue"] = "Cantonese",
        ["cantonese"] = "Cantonese"
    };

    private readonly NativeQwenEncoder _encoder;
    private readonly NativeLlamaHostSession _llama;
    private readonly GgufEmbeddingTable _embeddings;
    private readonly int _idImStart;
    private readonly int _idImEnd;
    private readonly int _idAudioStart;
    private readonly int _idAudioEnd;
    private readonly int _idAsrText;
    private readonly string? _alignerModelDir;
    private readonly string _alignerOnnxProvider;
    private readonly bool _alignerUseGpu;
    private readonly int _alignerNCtx;
    private readonly int _alignerDmlPadTo;
    private readonly int _alignerIdleSeconds;
    private readonly string? _customRuntimeDir;

    private Process? _alignerProcess;

    public string Backend => $"qwen_asr ({_encoder.ProviderLabel} + {(_llama.UsingGpu ? "Vulkan" : "CPU GGUF")})";
    public string RequestedBackend => $"qwen_asr ({_encoder.RequestedProviderLabel} + {(_llama.RequestedGpu ? "Vulkan" : "CPU GGUF")})";
    public string? FallbackReason => string.Join("; ", new[] { _encoder.FallbackReason, _llama.FallbackReason }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } s ? s : null;
    public string? LastAlignerBackend { get; private set; }
    public NativeInferenceTrace? LastTrace { get; private set; }

    public NativeQwenAsrEngine(
        string frontendPath,
        string backendPath,
        string ggufPath,
        string onnxProvider,
        bool useGpu,
        int nCtx,
        int dmlPadTo,
        string? alignerModelDir,
        string alignerOnnxProvider,
        bool alignerUseGpu,
        int alignerNCtx,
        int alignerDmlPadTo,
        int alignerIdleSeconds,
        string? customRuntimeDir)
    {
        _encoder = new NativeQwenEncoder(frontendPath, backendPath, onnxProvider, dmlPadTo);
        try
        {
            _llama = new NativeLlamaHostSession(ggufPath, useGpu, nCtx, nBatch: Math.Max(nCtx, 4096), nUbatch: 512, runtimeDir: customRuntimeDir);
            _embeddings = new GgufEmbeddingTable(ggufPath);
        }
        catch
        {
            _encoder.Dispose();
            throw;
        }

        _idImStart = _llama.TokenToId("<|im_start|>");
        _idImEnd = _llama.TokenToId("<|im_end|>");
        _idAudioStart = _llama.TokenToId("<|audio_start|>");
        _idAudioEnd = _llama.TokenToId("<|audio_end|>");
        _idAsrText = _llama.TokenToId(TranscriptTag);

        _alignerModelDir = alignerModelDir;
        _alignerOnnxProvider = alignerOnnxProvider;
        _alignerUseGpu = alignerUseGpu;
        _alignerNCtx = alignerNCtx;
        _alignerDmlPadTo = alignerDmlPadTo;
        _alignerIdleSeconds = alignerIdleSeconds;
        _customRuntimeDir = customRuntimeDir;
    }

    public NativeWorkerSegment[] Recognize(float[] samples, string task, string language, string[] hotwords, float temperature)
    {
        if (samples.Length == 0) return [];
        var duration = samples.Length / 16000.0;

        var sw = Stopwatch.StartNew();
        var (audioEmbd, audioFrames, audioDim) = _encoder.Encode(samples);
        var encodeMs = sw.ElapsedMilliseconds;
        if (audioFrames == 0) return [];

        var langName = NormalizeLanguage(language);
        var context = hotwords.Length switch
        {
            0 => null,
            1 => hotwords[0],
            _ => $"{HotwordHeading}: {string.Join(", ", hotwords)}."
        };

        sw.Restart();
        var text = "";
        if (string.IsNullOrWhiteSpace(context) || HasSpeechActivity(samples) ||
            !ConfirmsNoSpeechWithoutHotwords(audioEmbd, audioFrames, audioDim))
        {
            var (fullEmbd, nTotal) = BuildPromptEmbeddings(audioEmbd, audioFrames, audioDim, context, langName);
            text = DecodeWithRetry(fullEmbd, nTotal, temperature);
            if (hotwords.Length > 1 && IsHotwordPromptEcho(text, context!))
            {
                // Let Qwen emit its language and no-speech header before attempting a transcript.
                var (unbiased, unbiasedTokens) = BuildPromptEmbeddings(audioEmbd, audioFrames, audioDim,
                    context: null, language: null, prefillTranscriptTag: false);
                text = DecodeWithRetry(unbiased, unbiasedTokens, initialTemp: 0, requireTranscriptTag: true);
                if (langName is not null && text.Length > 0)
                {
                    var (forced, forcedTokens) = BuildPromptEmbeddings(audioEmbd, audioFrames, audioDim,
                        context: null, language: langName);
                    text = DecodeWithRetry(forced, forcedTokens, initialTemp: 0);
                }
            }
        }
        var decodeMs = sw.ElapsedMilliseconds;
        if (string.IsNullOrWhiteSpace(text))
        {
            LastTrace = BuildTrace(encodeMs, decodeMs, 0, null, null, null);
            return [];
        }

        if (!string.Equals(task, "file", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(_alignerModelDir) || !Directory.Exists(_alignerModelDir))
        {
            LastTrace = BuildTrace(encodeMs, decodeMs, 0, null, null, null);
            return [new NativeWorkerSegment(0, duration, text.Trim(), [])];
        }

        // Run Qwen3-ForcedAligner in isolated --aligner-worker subprocess (preserves DirectML isolation invariant)
        sw.Restart();
        var (alignedTokens, alignerFallbackReason) = RunIsolatedAligner(samples, text);
        var alignMs = sw.ElapsedMilliseconds;
        var alignerReq = $"{(_alignerOnnxProvider.Equals("DML", StringComparison.OrdinalIgnoreCase) || _alignerOnnxProvider.Equals("DirectML", StringComparison.OrdinalIgnoreCase) ? "DirectML" : "CPU")} + {(_alignerUseGpu ? "Vulkan" : "CPU GGUF")}";
        LastTrace = BuildTrace(encodeMs, decodeMs, alignMs, alignerReq, LastAlignerBackend, alignerFallbackReason);

        if (alignedTokens.Length == 0)
            return [new NativeWorkerSegment(0, duration, text.Trim(), [])];

        var intervals = alignedTokens
            .Where(t => !string.IsNullOrWhiteSpace(t.Text))
            .Select(t => (t.Text, t.Start, t.End))
            .ToList();
        return NativeSegmentBuilder.BuildSentenceSegments(text, intervals, duration);
    }

    private NativeInferenceTrace BuildTrace(
        long encodeMs, long decodeMs, long alignMs,
        string? alignerReq, string? alignerActual, string? alignerFallback)
    {
        var reasons = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(_encoder.FallbackReason)) reasons.Add(_encoder.FallbackReason);
        if (!string.IsNullOrWhiteSpace(_llama.FallbackReason)) reasons.Add(_llama.FallbackReason);
        var reason = reasons.Count > 0 ? string.Join("; ", reasons) : null;
        var req = RequestedBackend;
        var act = Backend;
        var fellBack = !string.Equals(req, act, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(reason)
            || (!string.IsNullOrWhiteSpace(alignerReq) && !string.IsNullOrWhiteSpace(alignerActual) &&
                !string.Equals(alignerReq, alignerActual, StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrWhiteSpace(alignerFallback);
        return new NativeInferenceTrace(req, act, fellBack, reason, encodeMs, decodeMs, alignMs,
            alignerReq, alignerActual, alignerFallback);
    }

    private (float[] FullEmbd, int TotalTokens) BuildPromptEmbeddings(
        float[] audioEmbd, int audioFrames, int audioDim, string? context, string? language, bool prefillTranscriptTag = true)
    {
        var prefixStr = $"system\n{(string.IsNullOrWhiteSpace(context) ? "You are a helpful assistant." : context)}";
        var prefixTokens = new List<int> { _idImStart };
        prefixTokens.AddRange(_llama.Tokenize(prefixStr));
        prefixTokens.Add(_idImEnd);
        prefixTokens.Add(_idImStart);
        prefixTokens.AddRange(_llama.Tokenize("user\n"));
        prefixTokens.Add(_idAudioStart);

        var suffixHead = language is not null ? $"assistant\nlanguage {language}" : "assistant\n";
        var suffixTokens = new List<int> { _idAudioEnd, _idImEnd, _idImStart };
        suffixTokens.AddRange(_llama.Tokenize(suffixHead));
        if (prefillTranscriptTag) suffixTokens.Add(_idAsrText);

        var nEmbd = _llama.EmbeddingDim;
        var nPre = prefixTokens.Count;
        var nSuf = suffixTokens.Count;
        var nTotal = nPre + audioFrames + nSuf;
        var fullEmbd = new float[nTotal * nEmbd];

        for (var i = 0; i < nPre; i++)
            _embeddings.CopyRow(prefixTokens[i], fullEmbd.AsSpan(i * nEmbd, nEmbd));

        var copyDim = Math.Min(audioDim, nEmbd);
        for (var f = 0; f < audioFrames; f++)
            Array.Copy(audioEmbd, f * audioDim, fullEmbd, (nPre + f) * nEmbd, copyDim);

        var sufStart = nPre + audioFrames;
        for (var i = 0; i < nSuf; i++)
            _embeddings.CopyRow(suffixTokens[i], fullEmbd.AsSpan((sufStart + i) * nEmbd, nEmbd));

        return (fullEmbd, nTotal);
    }

    private string DecodeWithRetry(float[] fullEmbd, int nTotal, float initialTemp, bool requireTranscriptTag = false)
    {
        var positions = CreatePositions(nTotal);
        var temp = initialTemp;
        int[] stopTokens = [_idImEnd];
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var (decoded, aborted) = _llama.Generate(
                fullEmbd, nTotal, positions, temp,
                topK: 50, topP: 1.0f,
                seed: (uint)Random.Shared.Next(1, int.MaxValue),
                maxNewTokens: 512,
                stopTokens: stopTokens,
                repeatWindow: 15,
                checkPuncAt30: false);

            if (!aborted)
            {
                var tag = decoded.IndexOf(TranscriptTag, StringComparison.Ordinal);
                if (requireTranscriptTag && (tag < 0 || IsNoSpeechHeader(decoded.AsSpan(0, tag)))) return "";
                return (tag < 0 ? decoded : decoded[(tag + TranscriptTag.Length)..]).Trim();
            }
            temp += 0.3f;
        }
        return "";
    }

    private static bool IsHotwordPromptEcho(string text, string context)
    {
        if (!text.StartsWith(HotwordHeading, StringComparison.OrdinalIgnoreCase)) return false;
        var transcript = TextSignature(text);
        if (transcript.Length <= TextSignature(HotwordHeading).Length) return false;
        var prompt = TextSignature(context);
        return prompt.StartsWith(transcript, StringComparison.Ordinal) || transcript.StartsWith(prompt, StringComparison.Ordinal);
    }

    private static string TextSignature(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private bool ConfirmsNoSpeechWithoutHotwords(float[] audioEmbd, int audioFrames, int audioDim)
    {
        // Let the model produce its own language and transcription header for the same encoded audio.
        var (embeddings, tokens) = BuildPromptEmbeddings(audioEmbd, audioFrames, audioDim,
            context: null, language: null, prefillTranscriptTag: false);
        var (decoded, aborted) = _llama.Generate(embeddings, tokens, CreatePositions(tokens), temperature: 0,
            topK: 50, topP: 1.0f, seed: 0, maxNewTokens: 6, stopTokens: [_idImEnd],
            repeatWindow: 0, checkPuncAt30: false);
        if (aborted) return false;

        var text = decoded.AsSpan().Trim();
        var tag = text.IndexOf(TranscriptTag, StringComparison.Ordinal);
        if (tag < 0) return text.IsEmpty || IsNoSpeechHeader(text);
        return (tag == 0 || IsNoSpeechHeader(text[..tag])) && text[(tag + TranscriptTag.Length)..].Trim().IsEmpty;
    }

    private static bool HasSpeechActivity(ReadOnlySpan<float> samples)
    {
        const int frameSamples = 320;
        // Require activity beyond the short initial burst that stationary noise can trigger.
        const int minimumSpeechFrames = 6;
        if (samples.Length < frameSamples * minimumSpeechFrames) return true;

        using var vad = new WebRtcVad { OperatingMode = OperatingMode.VeryAggressive };
        var frame = new short[frameSamples];
        var speechFrames = 0;
        for (var offset = 0; offset < samples.Length; offset += frameSamples)
        {
            var count = Math.Min(frameSamples, samples.Length - offset);
            for (var index = 0; index < count; index++)
                frame[index] = (short)Math.Clamp(MathF.Round(samples[offset + index] * 32768f), short.MinValue, short.MaxValue);
            frame.AsSpan(count).Clear();
            if (vad.HasSpeech(frame, SampleRate.Is16kHz, FrameLength.Is20ms) && ++speechFrames >= minimumSpeechFrames)
                return true;
        }
        return false;
    }

    private static bool IsNoSpeechHeader(ReadOnlySpan<char> text) =>
        text.Trim().Equals("language None", StringComparison.OrdinalIgnoreCase);

    private static int[] CreatePositions(int tokens)
    {
        var positions = new int[tokens * 4];
        for (var index = 0; index < tokens; index++)
        {
            positions[index] = index;
            positions[tokens + index] = index;
            positions[2 * tokens + index] = index;
        }
        return positions;
    }

    private (NativeWorkerToken[] Tokens, string? FallbackReason) RunIsolatedAligner(float[] samples, string text)
    {
        var effectiveUseGpu = _alignerUseGpu;
        string? fallbackReason = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            EnsureAlignerProcess();
            var proc = _alignerProcess!;

            var options = new Dictionary<string, JsonElement>
            {
                ["alignerModelDirectory"] = JsonSerializer.SerializeToElement(_alignerModelDir!),
                ["alignerNCtx"] = JsonSerializer.SerializeToElement(_alignerNCtx),
                ["alignerDmlPadTo"] = JsonSerializer.SerializeToElement(_alignerDmlPadTo),
                ["alignerIdleSeconds"] = JsonSerializer.SerializeToElement(_alignerIdleSeconds),
                ["text"] = JsonSerializer.SerializeToElement(text)
            };
            var req = new NativeWorkerRequest(
                "align", "qwen_aligner", _alignerModelDir!,
                _alignerOnnxProvider, effectiveUseGpu, "auto", [], "file", options);

            try
            {
                NativeWorkerProtocol.WriteRequestAsync(proc.StandardInput.BaseStream, req, samples).GetAwaiter().GetResult();
                var reply = NativeWorkerProtocol.ReadResponseAsync(proc.StandardOutput.BaseStream).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(reply.Error))
                {
                    if (effectiveUseGpu && attempt == 0 &&
                        (reply.Error.Contains("SEHException", StringComparison.OrdinalIgnoreCase) ||
                         reply.Error.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)))
                    {
                        StopAlignerProcess();
                        effectiveUseGpu = false;
                        fallbackReason = "Aligner Vulkan SEHException -> CPU GGUF";
                        continue;
                    }
                    throw new InvalidOperationException(reply.Error);
                }

                LastAlignerBackend = reply.Backend;
                var tokens = reply.Segments is { Length: > 0 } && reply.Segments[0].Tokens is { } t ? t : [];
                return (tokens, fallbackReason ?? reply.Trace?.FallbackReason);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException && effectiveUseGpu && attempt == 0)
            {
                StopAlignerProcess();
                effectiveUseGpu = false;
                fallbackReason = "Aligner Vulkan process exit -> CPU GGUF";
            }
        }
        return ([], fallbackReason);
    }

    private void EnsureAlignerProcess()
    {
        if (_alignerProcess is not null && !_alignerProcess.HasExited)
            return;

        StopAlignerProcess();
        var currentExe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine executable path.");
        var psi = new ProcessStartInfo
        {
            FileName = currentExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // If launched via dotnet.exe LocalTypeless.dll, forward the entry DLL
        var entryAsm = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        if (Path.GetFileNameWithoutExtension(currentExe).Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(entryAsm))
        {
            psi.ArgumentList.Add(entryAsm);
        }

        psi.ArgumentList.Add("--aligner-worker");
        if (!string.IsNullOrEmpty(_customRuntimeDir))
        {
            psi.ArgumentList.Add("--runtime-dir");
            psi.ArgumentList.Add(_customRuntimeDir);
        }

        _alignerProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start isolated aligner worker.");
        _alignerProcess.ErrorDataReceived += (_, _) => { };
        _alignerProcess.BeginErrorReadLine();
    }

    private void StopAlignerProcess()
    {
        if (_alignerProcess is null) return;
        try
        {
            if (!_alignerProcess.HasExited)
            {
                try { _alignerProcess.StandardInput.Close(); } catch { }
                if (!_alignerProcess.WaitForExit(2000))
                    _alignerProcess.Kill(entireProcessTree: true);
            }
        }
        catch { }
        finally
        {
            _alignerProcess.Dispose();
            _alignerProcess = null;
        }
    }

    private static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return null;
        return LanguageAliases.TryGetValue(language.Trim(), out var mapped) ? mapped : language.Trim();
    }

    public void Dispose()
    {
        StopAlignerProcess();
        _embeddings.Dispose();
        _llama.Dispose();
        _encoder.Dispose();
    }
}
