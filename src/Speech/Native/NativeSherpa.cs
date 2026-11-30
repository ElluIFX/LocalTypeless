using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalTypeless.Speech.Native;

internal static unsafe partial class SherpaNative
{
    private const string LibraryName = "sherpa-onnx-c-api";

    [StructLayout(LayoutKind.Sequential)]
    internal struct FeatureConfig
    {
        public int SampleRate;
        public int FeatureDim;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HomophoneReplacerConfig
    {
        public nint DictDir;
        public nint Lexicon;
        public nint RuleFsts;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineTransducerModelConfig
    {
        public nint Encoder;
        public nint Decoder;
        public nint Joiner;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineParaformerModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineNemoEncDecCtcModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineWhisperModelConfig
    {
        public nint Encoder;
        public nint Decoder;
        public nint Language;
        public nint Task;
        public int TailPaddings;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineTdnnModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineLMConfig
    {
        public nint Model;
        public float Scale;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineSenseVoiceModelConfig
    {
        public nint Model;
        public nint Language;
        public int UseItn;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineMoonshineModelConfig
    {
        public nint Preprocessor;
        public nint Encoder;
        public nint UncachedDecoder;
        public nint CachedDecoder;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineFireRedAsrModelConfig
    {
        public nint Encoder;
        public nint Decoder;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineDolphinModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineZipformerCtcModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineCanaryModelConfig
    {
        public nint Encoder;
        public nint Decoder;
        public nint SrcLang;
        public nint TgtLang;
        public int UsePnc;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineWenetCtcModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineOmnilingualAsrCtcModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineMedAsrCtcModelConfig
    {
        public nint Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineFunAsrNanoModelConfig
    {
        public nint EncoderAdaptor;
        public nint Llm;
        public nint Embedding;
        public nint Tokenizer;
        public nint SystemPrompt;
        public nint UserPrompt;
        public int MaxNewTokens;
        public float Temperature;
        public float TopP;
        public int Seed;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineModelConfig
    {
        public OfflineTransducerModelConfig Transducer;
        public OfflineParaformerModelConfig Paraformer;
        public OfflineNemoEncDecCtcModelConfig NemoCtc;
        public OfflineWhisperModelConfig Whisper;
        public OfflineTdnnModelConfig Tdnn;
        public nint Tokens;
        public int NumThreads;
        public int Debug;
        public nint Provider;
        public nint ModelType;
        public nint ModelingUnit;
        public nint BpeVocab;
        public nint TelespeechCtc;
        public OfflineSenseVoiceModelConfig SenseVoice;
        public OfflineMoonshineModelConfig Moonshine;
        public OfflineFireRedAsrModelConfig FireRedAsr;
        public OfflineDolphinModelConfig Dolphin;
        public OfflineZipformerCtcModelConfig ZipformerCtc;
        public OfflineCanaryModelConfig Canary;
        public OfflineWenetCtcModelConfig WenetCtc;
        public OfflineOmnilingualAsrCtcModelConfig Omnilingual;
        public OfflineMedAsrCtcModelConfig MedAsr;
        public OfflineFunAsrNanoModelConfig FunAsrNano;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineRecognizerConfig
    {
        public FeatureConfig FeatConfig;
        public OfflineModelConfig ModelConfig;
        public OfflineLMConfig LmConfig;
        public nint DecodingMethod;
        public int MaxActivePaths;
        public nint HotwordsFile;
        public float HotwordsScore;
        public nint RuleFsts;
        public nint RuleFars;
        public float BlankPenalty;
        public HomophoneReplacerConfig Hr;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflineRecognizerResult
    {
        public nint Text;
        public float* Timestamps;
        public int Count;
        public nint Tokens;
        public nint* TokensArr;
        public nint Json;
        public nint Lang;
        public nint Emotion;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflinePunctuationModelConfig
    {
        public nint CtTransformer;
        public int NumThreads;
        public int Debug;
        public nint Provider;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OfflinePunctuationConfig
    {
        public OfflinePunctuationModelConfig Model;
    }

    [LibraryImport(LibraryName)]
    internal static partial nint SherpaOnnxCreateOfflineRecognizer(OfflineRecognizerConfig* config);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxDestroyOfflineRecognizer(nint recognizer);

    [LibraryImport(LibraryName)]
    internal static partial nint SherpaOnnxCreateOfflineStream(nint recognizer);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxDestroyOfflineStream(nint stream);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxAcceptWaveformOffline(nint stream, int sampleRate, float* samples, int n);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxDecodeOfflineStream(nint recognizer, nint stream);

    [LibraryImport(LibraryName)]
    internal static partial OfflineRecognizerResult* SherpaOnnxGetOfflineStreamResult(nint stream);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxDestroyOfflineRecognizerResult(OfflineRecognizerResult* result);

    [LibraryImport(LibraryName)]
    internal static partial nint SherpaOnnxCreateOfflinePunctuation(OfflinePunctuationConfig* config);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOnnxDestroyOfflinePunctuation(nint punct);

    [LibraryImport(LibraryName)]
    internal static partial nint SherpaOfflinePunctuationAddPunct(nint punct, nint text);

    [LibraryImport(LibraryName)]
    internal static partial void SherpaOfflinePunctuationFreeText(nint text);
}

public sealed unsafe class NativeParaformerEngine : IDisposable
{
    private readonly nint _recognizer;
    private readonly nint _punctuation;

    public string RequestedBackend => "paraformer (CPU)";
    public string Backend => "paraformer (CPU)";
    public NativeInferenceTrace? LastTrace { get; private set; }

    public NativeParaformerEngine(string modelPath, string tokensPath, int numThreads, string? punctuationModelPath)
    {
        NativeRuntimeLoader.Initialize();

        var allocated = new List<nint>();
        nint AllocUtf8(string s)
        {
            var ptr = Marshal.StringToCoTaskMemUTF8(s);
            allocated.Add(ptr);
            return ptr;
        }

        try
        {
            var config = new SherpaNative.OfflineRecognizerConfig
            {
                FeatConfig = new SherpaNative.FeatureConfig { SampleRate = 16000, FeatureDim = 80 },
                ModelConfig = new SherpaNative.OfflineModelConfig
                {
                    Paraformer = new SherpaNative.OfflineParaformerModelConfig { Model = AllocUtf8(modelPath) },
                    Tokens = AllocUtf8(tokensPath),
                    NumThreads = Math.Max(1, numThreads),
                    Debug = 0,
                    Provider = AllocUtf8("cpu")
                },
                DecodingMethod = AllocUtf8("greedy_search"),
                MaxActivePaths = 4,
                HotwordsScore = 1.5f
            };

            _recognizer = SherpaNative.SherpaOnnxCreateOfflineRecognizer(&config);
            if (_recognizer == nint.Zero)
                throw new InvalidOperationException("Failed to create native Paraformer recognizer via sherpa-onnx.");

            if (!string.IsNullOrWhiteSpace(punctuationModelPath) && File.Exists(punctuationModelPath))
            {
                var puncConfig = new SherpaNative.OfflinePunctuationConfig
                {
                    Model = new SherpaNative.OfflinePunctuationModelConfig
                    {
                        CtTransformer = AllocUtf8(punctuationModelPath),
                        NumThreads = Math.Max(1, Math.Min(numThreads, 4)),
                        Debug = 0,
                        Provider = AllocUtf8("cpu")
                    }
                };
                _punctuation = SherpaNative.SherpaOnnxCreateOfflinePunctuation(&puncConfig);
            }
        }
        finally
        {
            foreach (var ptr in allocated)
                Marshal.FreeCoTaskMem(ptr);
        }
    }

    public NativeWorkerSegment[] Recognize(float[] samples, string task)
    {
        if (samples.Length == 0) return [];

        var duration = samples.Length / 16000.0;
        var stream = SherpaNative.SherpaOnnxCreateOfflineStream(_recognizer);
        if (stream == nint.Zero)
            throw new InvalidOperationException("Failed to create sherpa-onnx offline stream.");

        try
        {
            var decodeSw = Stopwatch.StartNew();
            fixed (float* pcmPtr = samples)
            {
                SherpaNative.SherpaOnnxAcceptWaveformOffline(stream, 16000, pcmPtr, samples.Length);
            }
            SherpaNative.SherpaOnnxDecodeOfflineStream(_recognizer, stream);
            decodeSw.Stop();
            LastTrace = new NativeInferenceTrace(RequestedBackend, Backend, false, null, 0, decodeSw.ElapsedMilliseconds);

            var resultPtr = SherpaNative.SherpaOnnxGetOfflineStreamResult(stream);
            if (resultPtr == null) return [];

            try
            {
                var rawTokens = new List<string>(resultPtr->Count);
                var rawTimestamps = new List<double>(resultPtr->Count);
                for (var i = 0; i < resultPtr->Count; i++)
                {
                    var tokenStr = resultPtr->TokensArr != null
                        ? Marshal.PtrToStringUTF8(resultPtr->TokensArr[i]) ?? ""
                        : "";
                    var ts = resultPtr->Timestamps != null ? resultPtr->Timestamps[i] : 0.0;
                    rawTokens.Add(tokenStr);
                    rawTimestamps.Add(ts);
                }

                var (tokens, timestamps) = PostProcessTokens(rawTokens, rawTimestamps);
                var joined = string.Concat(tokens).Trim();
                if (joined.Length == 0) return [];

                var normalized = NativeSegmentBuilder.NormalizeParaformerText(joined);
                var punctuated = AddPunctuation(normalized);

                if (!string.Equals(task, "file", StringComparison.OrdinalIgnoreCase))
                {
                    return [new NativeWorkerSegment(0, duration, punctuated, [])];
                }

                var intervals = BuildIntervals(tokens, timestamps, duration);
                return NativeSegmentBuilder.BuildSentenceSegments(punctuated, intervals, duration);
            }
            finally
            {
                SherpaNative.SherpaOnnxDestroyOfflineRecognizerResult(resultPtr);
            }
        }
        finally
        {
            SherpaNative.SherpaOnnxDestroyOfflineStream(stream);
        }
    }

    private string AddPunctuation(string text)
    {
        if (_punctuation == nint.Zero || string.IsNullOrWhiteSpace(text))
            return text;

        var inputPtr = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            var outputPtr = SherpaNative.SherpaOfflinePunctuationAddPunct(_punctuation, inputPtr);
            if (outputPtr == nint.Zero) return text;
            try
            {
                return Marshal.PtrToStringUTF8(outputPtr) ?? text;
            }
            finally
            {
                SherpaNative.SherpaOfflinePunctuationFreeText(outputPtr);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(inputPtr);
        }
    }

    private static List<(string Word, double Start, double End)> BuildIntervals(
        List<string> tokens,
        List<double> timestamps,
        double duration)
    {
        var intervals = new List<(string Word, double Start, double End)>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var word = tokens[i];
            if (string.IsNullOrWhiteSpace(word)) continue;
            var start = Math.Clamp(timestamps[i], 0.0, duration);
            double end;
            var nextIdx = i + 1;
            while (nextIdx < tokens.Count && string.IsNullOrWhiteSpace(tokens[nextIdx])) nextIdx++;
            if (nextIdx < timestamps.Count)
                end = Math.Clamp(Math.Min(timestamps[nextIdx], start + 0.5), start, duration);
            else
                end = Math.Clamp(Math.Min(duration, start + 0.25), start, duration);
            if (end <= start) end = Math.Min(duration, start + 0.04);
            intervals.Add((word, start, end));
        }
        return intervals;
    }

    private static bool IsPunct(string s) =>
        s.Length == 1 && "，。？！、,.?!:；".Contains(s[0]);

    private static bool IsAsciiLetter(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static (List<string> Tokens, List<double> Timestamps) PostProcessTokens(
        List<string> tokens,
        List<double> timestamps)
    {
        var merged = new List<(string Text, double Ts, bool IsEnglish)>(tokens.Count);
        var bpeParts = new StringBuilder();
        double? bpeTs = null;
        var asciiBuf = new StringBuilder();
        double? asciiTs = null;

        void FlushAscii()
        {
            if (asciiBuf.Length > 0)
            {
                merged.Add((asciiBuf.ToString(), asciiTs ?? 0.0, true));
                asciiBuf.Clear();
                asciiTs = null;
            }
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            var ts = timestamps[i];
            if (tok.EndsWith("@@", StringComparison.Ordinal))
            {
                FlushAscii();
                bpeParts.Append(tok.AsSpan(0, tok.Length - 2));
                bpeTs ??= ts;
            }
            else if (bpeParts.Length > 0)
            {
                FlushAscii();
                bpeParts.Append(tok);
                merged.Add((bpeParts.ToString(), bpeTs ?? ts, true));
                bpeParts.Clear();
                bpeTs = null;
            }
            else if (tok.Length == 1 && IsAsciiLetter(tok[0]))
            {
                asciiTs ??= ts;
                asciiBuf.Append(tok[0]);
            }
            else
            {
                FlushAscii();
                var isEng = tok.Length > 0 && IsAsciiLetter(tok[0]);
                merged.Add((tok, ts, isEng));
            }
        }

        FlushAscii();
        if (bpeParts.Length > 0)
            merged.Add((bpeParts.ToString(), bpeTs ?? 0.0, true));

        var resultTokens = new List<string>(merged.Count * 2);
        var resultTimestamps = new List<double>(merged.Count * 2);
        for (var i = 0; i < merged.Count; i++)
        {
            var (text, ts, isEng) = merged[i];
            if (i > 0)
            {
                var (prevText, _, prevEng) = merged[i - 1];
                var needSpace = (isEng && prevEng) ||
                    (isEng && !prevEng && !IsPunct(prevText)) ||
                    (!isEng && prevEng && !IsPunct(text));
                if (needSpace)
                {
                    resultTokens.Add(" ");
                    resultTimestamps.Add(ts);
                }
            }
            resultTokens.Add(text);
            resultTimestamps.Add(ts);
        }

        return (resultTokens, resultTimestamps);
    }

    public void Dispose()
    {
        if (_punctuation != nint.Zero)
            SherpaNative.SherpaOnnxDestroyOfflinePunctuation(_punctuation);
        if (_recognizer != nint.Zero)
            SherpaNative.SherpaOnnxDestroyOfflineRecognizer(_recognizer);
    }
}
