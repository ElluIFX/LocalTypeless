using System.Diagnostics;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeFunAsrNanoEngine : IDisposable
{
    private readonly InferenceSession _encSession;
    private readonly InferenceSession _ctcSession;
    private readonly KaldiFbankExtractor _fbank = new();
    private readonly NativeLlamaHostSession _llama;
    private readonly GgufEmbeddingTable _embeddings;
    private readonly Dictionary<int, string> _ctcVocab;
    private readonly int _ctcBlankId;
    private readonly bool _encFloat16;
    private readonly bool _ctcFloat16;
    private readonly int _dmlPadTo;
    private readonly int _nPredict;
    private readonly bool _requestedDml;
    private readonly string? _encoderFallbackReason;

    public bool ActiveDirectMl { get; }
    public bool ActiveVulkan => _llama.UsingGpu;
    public string RequestedBackend => $"fun_asr_nano ({(_requestedDml ? "DirectML" : "CPU")} + {(_llama.RequestedGpu ? "Vulkan" : "CPU")})";
    public string Backend => $"fun_asr_nano ({(ActiveDirectMl ? "DirectML" : "CPU")} + {(ActiveVulkan ? "Vulkan" : "CPU")})";
    public string? FallbackReason => string.Join("; ", new[] { _encoderFallbackReason, _llama.FallbackReason }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } s ? s : null;
    public NativeInferenceTrace? LastTrace { get; private set; }

    public NativeFunAsrNanoEngine(
        string encoderPath,
        string ctcPath,
        string decoderGgufPath,
        string tokensPath,
        string onnxProvider,
        bool llmUseGpu,
        int dmlPadTo = 30,
        int nPredict = 512,
        int nUbatch = 512)
    {
        NativeRuntimeLoader.Initialize();

        _requestedDml = onnxProvider.Equals("DirectML", StringComparison.OrdinalIgnoreCase)
            || onnxProvider.Equals("DML", StringComparison.OrdinalIgnoreCase);

        (_encSession, _ctcSession, ActiveDirectMl, _encoderFallbackReason) = CreateSessions(encoderPath, ctcPath, _requestedDml);
        _encFloat16 = _encSession.InputMetadata.First().Value.ElementDataType == TensorElementType.Float16;
        _ctcFloat16 = _ctcSession.InputMetadata.First().Value.ElementDataType == TensorElementType.Float16;
        _dmlPadTo = Math.Max(0, dmlPadTo);
        _nPredict = Math.Max(64, nPredict);

        (_ctcVocab, _ctcBlankId) = LoadCtcTokens(tokensPath);

        if (ActiveDirectMl && _dmlPadTo > 0)
            Warmup();

        _llama = new NativeLlamaHostSession(decoderGgufPath, llmUseGpu, nCtx: 2048, nBatch: 2048, nUbatch: nUbatch);
        _embeddings = new GgufEmbeddingTable(decoderGgufPath);
    }

    private static (InferenceSession Enc, InferenceSession Ctc, bool IsDml, string? FallbackReason) CreateSessions(
        string encoderPath, string ctcPath, bool wantDml)
    {
        string? fallbackReason = null;
        if (wantDml)
        {
            try
            {
                using var encOpts = BuildSessionOptions(useDml: true);
                var enc = new InferenceSession(encoderPath, encOpts);
                try
                {
                    using var ctcOpts = BuildSessionOptions(useDml: true);
                    var ctc = new InferenceSession(ctcPath, ctcOpts);
                    return (enc, ctc, true, null);
                }
                catch
                {
                    enc.Dispose();
                    throw;
                }
            }
            catch (Exception ex)
            {
                fallbackReason = $"DirectML encoder init failed ({ex.GetType().Name})";
            }
        }

        using var cpuEncOpts = BuildSessionOptions(useDml: false);
        var cpuEnc = new InferenceSession(encoderPath, cpuEncOpts);
        try
        {
            using var cpuCtcOpts = BuildSessionOptions(useDml: false);
            var cpuCtc = new InferenceSession(ctcPath, cpuCtcOpts);
            return (cpuEnc, cpuCtc, false, fallbackReason);
        }
        catch
        {
            cpuEnc.Dispose();
            throw;
        }
    }

    private static SessionOptions BuildSessionOptions(bool useDml)
    {
        var opts = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        opts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        opts.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        if (useDml)
        {
            opts.EnableMemoryPattern = false;
            opts.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            opts.AppendExecutionProvider_DML(0);
        }
        return opts;
    }

    private void Warmup()
    {
        var targetTLfr = (_dmlPadTo * 100 + 5) / 6 + 1;
        var dummyLfr = new float[targetTLfr * 560];
        var dummyMask = new float[targetTLfr];
        Array.Fill(dummyMask, 1.0f);

        var encInputs = new[]
        {
            CreateTensor("lfr_feat", dummyLfr, [1, targetTLfr, 560], _encFloat16),
            CreateTensor("mask", dummyMask, [1, targetTLfr], _encFloat16)
        };
        using var encRes = _encSession.Run(encInputs);

        var ctcInName = _ctcSession.InputMetadata.Keys.First();
        var dummyEnc = new float[targetTLfr * 512];
        var ctcInputs = new[] { CreateTensor(ctcInName, dummyEnc, [1, targetTLfr, 512], _ctcFloat16) };
        using var ctcRes = _ctcSession.Run(ctcInputs);
    }

    public NativeWorkerSegment[] Recognize(
        float[] samples, string task, string language, string[] hotwords, float temperature)
    {
        if (samples.Length < 1600) return [];
        var duration = samples.Length / 16000.0;

        // 1. Feature extraction + Encoder-Adaptor
        var encodeSw = Stopwatch.StartNew();
        var (lfrData, actualTLfr) = _fbank.ExtractLfr(samples);
        if (actualTLfr == 0) return [];

        var paddingSecs = ActiveDirectMl ? _dmlPadTo : Math.Min(_dmlPadTo, 1);
        var targetTLfr = paddingSecs > 0 ? (paddingSecs * 100 + 5) / 6 + 1 : actualTLfr;
        var feedLen = Math.Max(actualTLfr, targetTLfr);

        var lfrFeed = new float[feedLen * 560];
        Array.Copy(lfrData, 0, lfrFeed, 0, actualTLfr * 560);
        var maskFeed = new float[feedLen];
        Array.Fill(maskFeed, 1.0f, 0, actualTLfr);

        var encInputs = new[]
        {
            CreateTensor("lfr_feat", lfrFeed, [1, feedLen, 560], _encFloat16),
            CreateTensor("mask", maskFeed, [1, feedLen], _encFloat16)
        };
        using var encRes = _encSession.Run(encInputs);
        var encList = encRes.ToList();
        var encOutputVal = encList[0]; // [1, T_lfr, 512]
        var adaptorVal = encList[1];   // [1, T_adapt, 1024]

        // Slice valid adaptor embeddings
        var tMelValid = (samples.Length / 160) + 1;
        var tLfrValid = (tMelValid + 5) / 6;
        var olens1 = 1 + (tLfrValid - 3 + 2) / 2;
        var targetLen = (1 + (olens1 - 3 + 2) / 2 - 1) / 2 + 1;

        var (audioEmbd, audioFrames, audioDim) = ExtractSliced3D(adaptorVal, targetLen);
        encodeSw.Stop();
        if (audioFrames == 0) return [];

        // 2. CTC Head (needed for file subtitle timestamps)
        var isFileTask = string.Equals(task, "file", StringComparison.OrdinalIgnoreCase);
        List<(string Text, double Timestamp)> ctcTokens = [];
        var alignSw = Stopwatch.StartNew();
        if (isFileTask)
        {
            ctcTokens = RunCtcDecode(encOutputVal);
        }
        alignSw.Stop();

        // 3. Build Prompt Embeddings
        var decodeSw = Stopwatch.StartNew();
        var mappedLang = MapLanguage(language);
        var (fullEmbd, nTotal) = BuildPromptEmbeddings(audioEmbd, audioFrames, audioDim, hotwords, mappedLang);

        // 4. LLM Decode with retry circuit breaker
        var text = DecodeWithRetry(fullEmbd, nTotal, temperature);
        decodeSw.Stop();
        LastTrace = new NativeInferenceTrace(
            RequestedBackend,
            Backend,
            !string.Equals(RequestedBackend, Backend, StringComparison.Ordinal) || FallbackReason is not null,
            FallbackReason,
            encodeSw.ElapsedMilliseconds,
            decodeSw.ElapsedMilliseconds,
            isFileTask ? alignSw.ElapsedMilliseconds : 0);
        if (string.IsNullOrWhiteSpace(text) || text == "/sil") return [];

        if (!isFileTask || ctcTokens.Count == 0)
            return [new NativeWorkerSegment(0, duration, text, [])];

        // 5. Needleman-Wunsch CTC alignment
        var aligned = AlignCtcTimestamps(ctcTokens, text, timestampOffset: -0.24, duration);
        if (aligned.Count == 0)
            return [new NativeWorkerSegment(0, duration, text, [])];

        return NativeSegmentBuilder.BuildSentenceSegments(text, aligned, duration);
    }

    private List<(string Text, double Timestamp)> RunCtcDecode(DisposableNamedOnnxValue encOutputVal)
    {
        var ctcInName = _ctcSession.InputMetadata.Keys.First();
        NamedOnnxValue ctcInput;
        if (encOutputVal.ElementType == TensorElementType.Float16 && _ctcFloat16)
        {
            var t = encOutputVal.AsTensor<Float16>();
            ctcInput = NamedOnnxValue.CreateFromTensor(ctcInName, new DenseTensor<Float16>(t.ToArray(), t.Dimensions.ToArray()));
        }
        else if (encOutputVal.ElementType == TensorElementType.Float && !_ctcFloat16)
        {
            var t = encOutputVal.AsTensor<float>();
            ctcInput = NamedOnnxValue.CreateFromTensor(ctcInName, new DenseTensor<float>(t.ToArray(), t.Dimensions.ToArray()));
        }
        else
        {
            var (data, frames, dim) = ExtractSliced3D(encOutputVal, int.MaxValue);
            ctcInput = CreateTensor(ctcInName, data, [1, frames, dim], _ctcFloat16);
        }

        using var ctcRes = _ctcSession.Run([ctcInput]);
        var topkIndicesVal = ctcRes.Skip(1).First();

        int[] top1;
        if (topkIndicesVal.ElementType == TensorElementType.Int64)
        {
            var t = topkIndicesVal.AsTensor<long>();
            var len = t.Dimensions[1];
            top1 = new int[len];
            for (var i = 0; i < len; i++) top1[i] = (int)t[0, i, 0];
        }
        else
        {
            var t = topkIndicesVal.AsTensor<int>();
            var len = t.Dimensions[1];
            top1 = new int[len];
            for (var i = 0; i < len; i++) top1[i] = t[0, i, 0];
        }

        var results = new List<(string Text, double Timestamp)>();
        if (top1.Length == 0) return results;

        var curr = top1[0];
        var startIdx = 0;
        for (var i = 1; i <= top1.Length; i++)
        {
            if (i == top1.Length || top1[i] != curr)
            {
                if (curr != _ctcBlankId && _ctcVocab.TryGetValue(curr, out var tok) && tok.Length > 0)
                    results.Add((tok, Math.Max(startIdx * 0.060, 0.0)));
                if (i < top1.Length)
                {
                    curr = top1[i];
                    startIdx = i;
                }
            }
        }
        return results;
    }

    private (float[] FullEmbd, int TotalTokens) BuildPromptEmbeddings(
        float[] audioEmbd, int audioFrames, int audioDim, string[] hotwords, string? language)
    {
        var sb = new StringBuilder();
        sb.Append("<|im_start|>system\nYou are a helpful assistant.<|im_end|>\n<|im_start|>user\n");
        if (hotwords.Length > 0)
        {
            sb.Append("热词列表：[");
            sb.Append(string.Join(", ", hotwords));
            sb.Append("]\n");
        }
        sb.Append(string.IsNullOrEmpty(language) ? "语音转写：" : $"语音转写成{language}：");

        var prefixTokens = _llama.Tokenize(sb.ToString(), addSpecial: false, parseSpecial: true);
        var suffixTokens = _llama.Tokenize("<|im_end|>\n<|im_start|>assistant\n", addSpecial: false, parseSpecial: true);

        var nEmbd = _llama.EmbeddingDim;
        var nTotal = prefixTokens.Length + audioFrames + suffixTokens.Length;
        var fullEmbd = new float[nTotal * nEmbd];

        for (var i = 0; i < prefixTokens.Length; i++)
            _embeddings.CopyRow(prefixTokens[i], fullEmbd.AsSpan(i * nEmbd, nEmbd));

        var copyDim = Math.Min(audioDim, nEmbd);
        for (var f = 0; f < audioFrames; f++)
            Array.Copy(audioEmbd, f * audioDim, fullEmbd, (prefixTokens.Length + f) * nEmbd, copyDim);

        var sufStart = prefixTokens.Length + audioFrames;
        for (var i = 0; i < suffixTokens.Length; i++)
            _embeddings.CopyRow(suffixTokens[i], fullEmbd.AsSpan((sufStart + i) * nEmbd, nEmbd));

        return (fullEmbd, nTotal);
    }

    private string DecodeWithRetry(float[] fullEmbd, int nTotal, float initialTemp)
    {
        var temp = initialTemp;
        var lastText = "";
        int[] stopTokens = [151643, 151645];
        for (var attempt = 0; attempt < 7; attempt++)
        {
            var (text, aborted) = _llama.Generate(
                fullEmbd, nTotal, null, temp,
                topK: 50, topP: 1.0f,
                seed: (uint)Random.Shared.Next(1, int.MaxValue),
                maxNewTokens: _nPredict,
                stopTokens: stopTokens,
                repeatWindow: 30,
                checkPuncAt30: true);
            lastText = text;
            if (!aborted) return text.Trim();
            temp += 0.3f;
        }
        return lastText.Trim();
    }

    private static List<(string Word, double Start, double End)> AlignCtcTimestamps(
        List<(string Text, double Timestamp)> ctcResults,
        string llmText,
        double timestampOffset,
        double duration)
    {
        var ctcChars = new List<(char Ch, double Ts)>();
        foreach (var (text, ts) in ctcResults)
        {
            for (var i = 0; i < text.Length; i++)
                ctcChars.Add((text[i], ts + i * 0.08));
        }
        if (ctcChars.Count == 0 || llmText.Length == 0)
            return [];

        var n = ctcChars.Count + 1;
        var m = llmText.Length + 1;
        var score = new float[n * m];
        var trace = new byte[n * m]; // 1=diag, 2=up, 3=left

        for (var i = 0; i < n; i++) score[i * m] = -i;
        for (var j = 0; j < m; j++) score[j] = -j;

        for (var i = 1; i < n; i++)
        {
            var c1 = char.ToLowerInvariant(ctcChars[i - 1].Ch);
            var row = i * m;
            var prevRow = (i - 1) * m;
            for (var j = 1; j < m; j++)
            {
                var c2 = char.ToLowerInvariant(llmText[j - 1]);
                var sDiag = score[prevRow + j - 1] + (c1 == c2 ? 1.0f : -1.0f);
                var sUp = score[prevRow + j] - 1.0f;
                var sLeft = score[row + j - 1] - 1.0f;

                if (sDiag >= sUp && sDiag >= sLeft)
                {
                    score[row + j] = sDiag;
                    trace[row + j] = 1;
                }
                else if (sUp >= sLeft)
                {
                    score[row + j] = sUp;
                    trace[row + j] = 2;
                }
                else
                {
                    score[row + j] = sLeft;
                    trace[row + j] = 3;
                }
            }
        }

        var alignedTs = new double?[llmText.Length];
        int ci = n - 1, cj = m - 1;
        while (ci > 0 || cj > 0)
        {
            var tr = trace[ci * m + cj];
            if (ci > 0 && cj > 0 && tr == 1)
            {
                alignedTs[cj - 1] = ctcChars[ci - 1].Ts;
                ci--;
                cj--;
            }
            else if (ci > 0 && (cj == 0 || tr == 2))
            {
                ci--;
            }
            else
            {
                alignedTs[cj - 1] = null;
                cj--;
            }
        }

        var anchors = new List<(int Idx, double Ts)>();
        for (var idx = 0; idx < alignedTs.Length; idx++)
        {
            if (alignedTs[idx].HasValue)
                anchors.Add((idx, alignedTs[idx]!.Value));
        }

        var charItems = new List<(string Text, double Start)>(llmText.Length);
        for (var idx = 0; idx < llmText.Length; idx++)
        {
            double ts;
            if (alignedTs[idx].HasValue)
            {
                ts = alignedTs[idx]!.Value;
            }
            else
            {
                (int Idx, double Ts)? prev = null, next = null;
                foreach (var a in anchors)
                {
                    if (a.Idx < idx) prev = a;
                    else if (a.Idx > idx) { next = a; break; }
                }
                if (prev.HasValue && next.HasValue)
                    ts = prev.Value.Ts + (idx - prev.Value.Idx) * (next.Value.Ts - prev.Value.Ts) / (next.Value.Idx - prev.Value.Idx);
                else if (prev.HasValue)
                    ts = prev.Value.Ts + 0.05;
                else if (next.HasValue)
                    ts = Math.Max(0.0, next.Value.Ts - 0.05);
                else
                    ts = 0.0;
            }
            charItems.Add((llmText[idx].ToString(), Math.Max(ts + timestampOffset, 0.0)));
        }

        // Merge consecutive ASCII English letters into words
        var merged = new List<(string Text, double Start)>(charItems.Count);
        var wordBuf = new StringBuilder();
        var wordStart = 0.0;
        foreach (var (ch, start) in charItems)
        {
            var c = ch[0];
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
            {
                if (wordBuf.Length == 0) wordStart = start;
                wordBuf.Append(c);
            }
            else
            {
                if (wordBuf.Length > 0)
                {
                    merged.Add((wordBuf.ToString(), wordStart));
                    wordBuf.Clear();
                }
                merged.Add((ch, start));
            }
        }
        if (wordBuf.Length > 0)
            merged.Add((wordBuf.ToString(), wordStart));

        var intervals = new List<(string Word, double Start, double End)>(merged.Count);
        for (var i = 0; i < merged.Count; i++)
        {
            var start = Math.Clamp(merged[i].Start, 0.0, duration);
            var end = i + 1 < merged.Count
                ? Math.Clamp(Math.Min(merged[i + 1].Start, start + 0.5), start, duration)
                : Math.Clamp(Math.Min(duration, start + 0.25), start, duration);
            if (end <= start) end = Math.Min(duration, start + 0.04);
            intervals.Add((merged[i].Text, start, end));
        }
        return intervals;
    }

    private static (Dictionary<int, string> Vocab, int BlankId) LoadCtcTokens(string path)
    {
        var vocab = new Dictionary<int, string>();
        var blankId = -1;
        if (!File.Exists(path)) return (vocab, 0);

        foreach (var rawLine in File.ReadLines(path, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string tokRaw;
            int id;
            if (parts.Length == 1)
            {
                tokRaw = " ";
                if (!int.TryParse(parts[0], out id)) continue;
            }
            else
            {
                tokRaw = parts[0];
                if (!int.TryParse(parts[1], out id)) continue;
            }

            string text;
            try
            {
                text = Encoding.UTF8.GetString(Convert.FromBase64String(tokRaw));
            }
            catch
            {
                text = tokRaw;
            }
            vocab[id] = text;
            var clean = text.Trim().ToLowerInvariant();
            if (blankId < 0 && clean is "<blk>" or "<blank>" or "<pad>")
                blankId = id;
        }
        if (blankId < 0 && vocab.Count > 0)
            blankId = vocab.Keys.Max();
        return (vocab, Math.Max(0, blankId));
    }

    private static string? MapLanguage(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        null or "" or "auto" => null,
        "zh" or "chinese" => "中文",
        "en" or "english" => "英文",
        "ja" or "japanese" => "日文",
        "ko" or "korean" => "韩文",
        "yue" or "cantonese" => "粤语",
        _ => language
    };

    private static NamedOnnxValue CreateTensor(string name, float[] data, int[] dims, bool asFloat16)
    {
        if (!asFloat16)
            return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(data, dims));
        var f16 = new Float16[data.Length];
        for (var i = 0; i < data.Length; i++) f16[i] = (Float16)data[i];
        return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<Float16>(f16, dims));
    }

    private static (float[] Data, int Frames, int Dim) ExtractSliced3D(DisposableNamedOnnxValue output, int maxFrames)
    {
        if (output.ElementType == TensorElementType.Float16)
        {
            var t = output.AsTensor<Float16>();
            var frames = Math.Min(t.Dimensions[1], maxFrames);
            var dim = t.Dimensions[2];
            var result = new float[frames * dim];
            var raw = t.ToArray();
            var count = frames * dim;
            for (var i = 0; i < count; i++) result[i] = (float)raw[i];
            return (result, frames, dim);
        }
        var tf = output.AsTensor<float>();
        var f = Math.Min(tf.Dimensions[1], maxFrames);
        var d = tf.Dimensions[2];
        var res = new float[f * d];
        var rawF = tf.ToArray();
        Array.Copy(rawF, 0, res, 0, f * d);
        return (res, f, d);
    }

    public void Dispose()
    {
        _llama.Dispose();
        _ctcSession.Dispose();
        _encSession.Dispose();
    }
}
