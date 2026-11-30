using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeSenseVoiceEngine : IDisposable
{
    private readonly InferenceSession _encSession;
    private readonly InferenceSession _decSession;
    private readonly KaldiFbankExtractor _fbank = new();
    private readonly SentencePieceVocab _vocab;
    private readonly Dictionary<string, int> _lidDict;
    private readonly Dictionary<string, int> _itnDict;
    private readonly bool _encFloat16;
    private readonly bool _decFloat16;
    private readonly int _fixedLen;
    private readonly bool _requestedDml;

    public bool ActiveDirectMl { get; }
    public string RequestedBackend => $"sensevoice ({(_requestedDml ? "DirectML" : "CPU")})";
    public string Backend => $"sensevoice ({(ActiveDirectMl ? "DirectML" : "CPU")})";
    public string? FallbackReason { get; }
    public NativeInferenceTrace? LastTrace { get; private set; }

    public NativeSenseVoiceEngine(
        string encoderPath,
        string decoderPath,
        string tokenizerPath,
        string onnxProvider,
        int dmlPadTo = 30)
    {
        NativeRuntimeLoader.Initialize();

        _requestedDml = onnxProvider.Equals("DirectML", StringComparison.OrdinalIgnoreCase)
            || onnxProvider.Equals("DML", StringComparison.OrdinalIgnoreCase);

        (_encSession, _decSession, ActiveDirectMl, FallbackReason) = CreateSessions(encoderPath, decoderPath, _requestedDml);
        _vocab = new SentencePieceVocab(tokenizerPath);

        var meta = _encSession.ModelMetadata.CustomMetadataMap;
        _lidDict = meta.TryGetValue("lid_dict", out var lidJson)
            ? JsonSerializer.Deserialize<Dictionary<string, int>>(lidJson) ?? DefaultLidDict()
            : DefaultLidDict();
        _itnDict = meta.TryGetValue("textnorm_dict", out var itnJson)
            ? JsonSerializer.Deserialize<Dictionary<string, int>>(itnJson) ?? DefaultItnDict()
            : DefaultItnDict();

        _encFloat16 = _encSession.InputMetadata.First().Value.ElementDataType == TensorElementType.Float16;
        _decFloat16 = _decSession.InputMetadata.First().Value.ElementDataType == TensorElementType.Float16;
        _fixedLen = Math.Max(0, dmlPadTo) * 17;

        if (ActiveDirectMl && _fixedLen > 0)
            Warmup();
    }

    private static (InferenceSession Enc, InferenceSession Dec, bool IsDml, string? FallbackReason) CreateSessions(
        string encoderPath, string decoderPath, bool wantDml)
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
                    using var decOpts = BuildSessionOptions(useDml: true);
                    var dec = new InferenceSession(decoderPath, decOpts);
                    return (enc, dec, true, null);
                }
                catch
                {
                    enc.Dispose();
                    throw;
                }
            }
            catch (Exception ex)
            {
                fallbackReason = $"DirectML init failed ({ex.GetType().Name})";
            }
        }

        using var cpuEncOpts = BuildSessionOptions(useDml: false);
        var cpuEnc = new InferenceSession(encoderPath, cpuEncOpts);
        try
        {
            using var cpuDecOpts = BuildSessionOptions(useDml: false);
            var cpuDec = new InferenceSession(decoderPath, cpuDecOpts);
            return (cpuEnc, cpuDec, false, fallbackReason);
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
        var dummyFeat = new float[_fixedLen * 560];
        var dummyMask = new float[_fixedLen];
        Array.Fill(dummyMask, 1.0f);
        var dummyPrompt = new long[4];

        var encInputs = new[]
        {
            CreateTensor("speech_feat", dummyFeat, [1, _fixedLen, 560], _encFloat16),
            CreateTensor("mask", dummyMask, [1, _fixedLen], _encFloat16),
            NamedOnnxValue.CreateFromTensor("prompt_ids", new DenseTensor<long>(dummyPrompt, [1, 4]))
        };
        using var encRes = _encSession.Run(encInputs);

        var dummyDec = new float[(_fixedLen + 4) * 512];
        var decInputs = new[] { CreateTensor("enc_out", dummyDec, [1, _fixedLen + 4, 512], _decFloat16) };
        using var decRes = _decSession.Run(decInputs);
    }

    public NativeWorkerSegment[] Recognize(float[] samples, string task, string language, bool useItn)
    {
        if (samples.Length == 0) return [];
        var duration = samples.Length / 16000.0;
        var (lfrData, tValid) = _fbank.ExtractLfr(samples);
        if (tValid == 0) return [];

        var lidKey = NormalizeLid(language);
        var lidIdx = _lidDict.TryGetValue(lidKey, out var li) ? li : 0;
        var itnIdx = _itnDict.TryGetValue(useItn ? "withitn" : "woitn", out var ii) ? ii : 14;
        var promptIds = new long[] { lidIdx, 1, 2, itnIdx };

        var tTarget = ActiveDirectMl && _fixedLen > 0 && tValid < _fixedLen ? _fixedLen : tValid;
        var featBuf = new float[tTarget * 560];
        Array.Copy(lfrData, 0, featBuf, 0, tValid * 560);
        if (tTarget > tValid)
        {
            var lastRowOff = (tValid - 1) * 560;
            for (var r = tValid; r < tTarget; r++)
                Array.Copy(lfrData, lastRowOff, featBuf, r * 560, 560);
        }

        var maskBuf = new float[tTarget];
        Array.Fill(maskBuf, 1.0f, 0, tValid);

        var encInputs = new[]
        {
            CreateTensor("speech_feat", featBuf, [1, tTarget, 560], _encFloat16),
            CreateTensor("mask", maskBuf, [1, tTarget], _encFloat16),
            NamedOnnxValue.CreateFromTensor("prompt_ids", new DenseTensor<long>(promptIds, [1, 4]))
        };

        var encodeSw = Stopwatch.StartNew();
        using var encResults = _encSession.Run(encInputs);
        var (encOut, encFrames, encDim) = ExtractFloat3D(encResults.First());
        encodeSw.Stop();

        var decodeSw = Stopwatch.StartNew();
        var decInputs = new[] { CreateTensor("enc_out", encOut, [1, encFrames, encDim], _decFloat16) };
        using var decResults = _decSession.Run(decInputs);
        var topkIndicesVal = decResults.Skip(1).First();

        var top1Ids = ExtractTop1Indices(topkIndicesVal, promptLen: 4, tValid);
        var intervals = CollapseCtc(top1Ids, duration);
        decodeSw.Stop();
        LastTrace = new NativeInferenceTrace(
            RequestedBackend,
            Backend,
            !string.Equals(RequestedBackend, Backend, StringComparison.Ordinal) || FallbackReason is not null,
            FallbackReason,
            encodeSw.ElapsedMilliseconds,
            decodeSw.ElapsedMilliseconds);
        if (intervals.Count == 0) return [];

        var sb = new StringBuilder(intervals.Count * 2);
        foreach (var item in intervals) sb.Append(item.Word);
        var text = sb.ToString().Trim();
        if (text.Length == 0) return [];

        if (!string.Equals(task, "file", StringComparison.OrdinalIgnoreCase))
            return [new NativeWorkerSegment(0, duration, text, [])];

        return NativeSegmentBuilder.BuildSentenceSegments(text, intervals, duration);
    }

    private static int[] ExtractTop1Indices(DisposableNamedOnnxValue val, int promptLen, int tValid)
    {
        var result = new int[tValid];
        if (val.ElementType == TensorElementType.Int64)
        {
            var t = val.AsTensor<long>();
            var end = Math.Min(tValid, t.Dimensions[1] - promptLen);
            for (var i = 0; i < end; i++)
                result[i] = (int)t[0, promptLen + i, 0];
        }
        else
        {
            var t = val.AsTensor<int>();
            var end = Math.Min(tValid, t.Dimensions[1] - promptLen);
            for (var i = 0; i < end; i++)
                result[i] = t[0, promptLen + i, 0];
        }
        return result;
    }

    private List<(string Word, double Start, double End)> CollapseCtc(int[] top1Ids, double duration)
    {
        var collapsed = new List<(int Id, int Frame)>();
        if (top1Ids.Length > 0)
        {
            var curr = top1Ids[0];
            var startFrame = 0;
            for (var i = 1; i < top1Ids.Length; i++)
            {
                if (top1Ids[i] != curr)
                {
                    collapsed.Add((curr, startFrame));
                    curr = top1Ids[i];
                    startFrame = i;
                }
            }
            collapsed.Add((curr, startFrame));
        }

        var rawItems = new List<(string Text, double Start)>();
        foreach (var (tid, fidx) in collapsed)
        {
            if (tid == 0) continue; // blank_id
            var piece = _vocab.IdToPiece(tid).Replace('\u2581', ' ');
            if (piece.Length == 0 || (piece.StartsWith("<|", StringComparison.Ordinal) && piece.EndsWith("|>", StringComparison.Ordinal)))
                continue;
            if (string.IsNullOrWhiteSpace(piece) && piece != " ")
                continue;
            rawItems.Add((piece, Math.Round(fidx * 0.060, 3)));
        }

        var intervals = new List<(string Word, double Start, double End)>(rawItems.Count);
        for (var i = 0; i < rawItems.Count; i++)
        {
            var start = Math.Clamp(rawItems[i].Start, 0.0, duration);
            var end = i + 1 < rawItems.Count
                ? Math.Clamp(Math.Min(rawItems[i + 1].Start, start + 0.5), start, duration)
                : Math.Clamp(Math.Min(duration, start + 0.25), start, duration);
            if (end <= start) end = Math.Min(duration, start + 0.04);
            intervals.Add((rawItems[i].Text, start, end));
        }
        return intervals;
    }

    private static string NormalizeLid(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "zh" or "chinese" => "zh",
        "en" or "english" => "en",
        "ja" or "japanese" => "ja",
        "ko" or "korean" => "ko",
        "yue" or "cantonese" => "yue",
        _ => "auto"
    };

    private static Dictionary<string, int> DefaultLidDict() =>
        new(StringComparer.OrdinalIgnoreCase) { ["auto"] = 0, ["zh"] = 3, ["en"] = 4, ["yue"] = 7, ["ja"] = 11, ["ko"] = 12 };

    private static Dictionary<string, int> DefaultItnDict() =>
        new(StringComparer.OrdinalIgnoreCase) { ["withitn"] = 14, ["woitn"] = 15 };

    private static NamedOnnxValue CreateTensor(string name, float[] data, int[] dims, bool asFloat16)
    {
        if (!asFloat16)
            return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(data, dims));
        var f16 = new Float16[data.Length];
        for (var i = 0; i < data.Length; i++) f16[i] = (Float16)data[i];
        return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<Float16>(f16, dims));
    }

    private static (float[] Data, int Frames, int Dim) ExtractFloat3D(DisposableNamedOnnxValue output)
    {
        if (output.ElementType == TensorElementType.Float16)
        {
            var t = output.AsTensor<Float16>();
            var raw = t.ToArray();
            var floats = new float[raw.Length];
            for (var i = 0; i < raw.Length; i++) floats[i] = (float)raw[i];
            return (floats, t.Dimensions[1], t.Dimensions[2]);
        }
        var tf = output.AsTensor<float>();
        return (tf.ToArray(), tf.Dimensions[1], tf.Dimensions[2]);
    }

    public void Dispose()
    {
        _decSession.Dispose();
        _encSession.Dispose();
    }
}
