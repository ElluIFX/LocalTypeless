using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeQwenAlignerEngine : IDisposable
{
    private const double StepSeconds = 0.080;
    private readonly NativeQwenEncoder _encoder;
    private readonly NativeLlamaHostSession _llama;
    private readonly GgufEmbeddingTable _embeddings;
    private readonly int _idAudioStart;
    private readonly int _idAudioEnd;
    private readonly int _idTimestamp;

    public string RequestedBackend => $"{_encoder.RequestedProviderLabel} + {(_llama.RequestedGpu ? "Vulkan" : "CPU GGUF")}";
    public string Backend => $"{_encoder.ProviderLabel} + {(_llama.UsingGpu ? "Vulkan" : "CPU GGUF")}";
    public string? FallbackReason => string.Join("; ", new[] { _encoder.FallbackReason, _llama.FallbackReason }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } s ? s : null;
    public NativeInferenceTrace? LastTrace { get; private set; }

    public NativeQwenAlignerEngine(
        string frontendPath,
        string backendPath,
        string ggufPath,
        string onnxProvider,
        bool useGpu,
        int nCtx = 3072,
        int dmlPadTo = 30)
    {
        _encoder = new NativeQwenEncoder(frontendPath, backendPath, onnxProvider, dmlPadTo);
        try
        {
            _llama = new NativeLlamaHostSession(ggufPath, useGpu, nCtx, nBatch: nCtx, nUbatch: 512);
            _embeddings = new GgufEmbeddingTable(ggufPath);
        }
        catch
        {
            _encoder.Dispose();
            throw;
        }

        _idAudioStart = _llama.TokenToId("<|audio_start|>");
        _idAudioEnd = _llama.TokenToId("<|audio_end|>");
        _idTimestamp = _llama.TokenToId("<timestamp>");
    }

    public NativeWorkerToken[] Align(float[] audio, string text)
    {
        if (audio.Length == 0 || string.IsNullOrWhiteSpace(text))
            return [];

        var encodeSw = Stopwatch.StartNew();
        var (audioEmbd, audioFrames, audioDim) = _encoder.Encode(audio);
        encodeSw.Stop();
        if (audioFrames == 0)
            return [];

        var words = TokenizeGeneral(text);
        if (words.Count == 0)
            return [];

        var postIds = new List<int>(words.Count * 4) { _idAudioEnd };
        var tsPositions = new List<int>(words.Count * 2);
        var prefixLen = 1 + audioFrames + 1; // <|audio_start|> + audio + <|audio_end|>
        var currentPostLen = 0;

        foreach (var word in words)
        {
            var wordTokens = _llama.Tokenize(word);
            postIds.AddRange(wordTokens);
            currentPostLen += wordTokens.Length;

            tsPositions.Add(prefixLen + currentPostLen);
            postIds.Add(_idTimestamp);
            currentPostLen++;

            tsPositions.Add(prefixLen + currentPostLen);
            postIds.Add(_idTimestamp);
            currentPostLen++;
        }

        var nEmbd = _llama.EmbeddingDim;
        var nTotal = 1 + audioFrames + postIds.Count;
        var fullEmbd = new float[nTotal * nEmbd];

        _embeddings.CopyRow(_idAudioStart, fullEmbd.AsSpan(0, nEmbd));
        var copyDim = Math.Min(audioDim, nEmbd);
        for (var f = 0; f < audioFrames; f++)
            Array.Copy(audioEmbd, f * audioDim, fullEmbd, (1 + f) * nEmbd, copyDim);

        var postStart = 1 + audioFrames;
        for (var i = 0; i < postIds.Count; i++)
            _embeddings.CopyRow(postIds[i], fullEmbd.AsSpan((postStart + i) * nEmbd, nEmbd));

        // 4-plane MRoPE positions: [0..nTotal, 0..nTotal, 0..nTotal, zeros]
        var posArr = new int[nTotal * 4];
        for (var i = 0; i < nTotal; i++)
        {
            posArr[i] = i;
            posArr[nTotal + i] = i;
            posArr[2 * nTotal + i] = i;
        }

        var tsPosArray = tsPositions.ToArray();
        var decodeSw = Stopwatch.StartNew();
        var rawTs = _llama.AlignArgmax(fullEmbd, nTotal, posArr, tsPosArray, maxClass: 4000);
        decodeSw.Stop();

        LastTrace = new NativeInferenceTrace(
            RequestedBackend,
            Backend,
            !string.Equals(RequestedBackend, Backend, StringComparison.Ordinal) || FallbackReason is not null,
            FallbackReason,
            encodeSw.ElapsedMilliseconds,
            decodeSw.ElapsedMilliseconds);

        var fixedTs = FixTimestamps(rawTs);
        var duration = audio.Length / 16000.0;
        var rawItems = new List<NativeWorkerToken>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            var start = Math.Clamp(fixedTs[i * 2] * StepSeconds, 0.0, duration);
            var end = Math.Clamp(fixedTs[i * 2 + 1] * StepSeconds, start, duration);
            rawItems.Add(new NativeWorkerToken(start, end, words[i]));
        }

        return Reconcile(text, rawItems).ToArray();
    }

    private static bool IsKeptChar(char ch)
    {
        if (ch == '\'') return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
        return cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
            or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;
    }

    private static bool IsCjkChar(char ch) =>
        (ch >= 0x4E00 && ch <= 0x9FFF) ||
        (ch >= 0x3400 && ch <= 0x4DBF) ||
        (ch >= 0xF900 && ch <= 0xFAFF);

    private static List<string> TokenizeGeneral(string text)
    {
        var tokens = new List<string>();
        var buf = new StringBuilder();
        foreach (var seg in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            buf.Clear();
            foreach (var ch in seg)
            {
                if (!IsKeptChar(ch)) continue;
                if (IsCjkChar(ch))
                {
                    if (buf.Length > 0)
                    {
                        tokens.Add(buf.ToString());
                        buf.Clear();
                    }
                    tokens.Add(ch.ToString());
                }
                else
                {
                    buf.Append(ch);
                }
            }
            if (buf.Length > 0)
                tokens.Add(buf.ToString());
        }
        return tokens;
    }

    private static int[] FixTimestamps(int[] data)
    {
        var n = data.Length;
        if (n == 0) return [];

        var dp = new int[n];
        var parent = new int[n];
        Array.Fill(dp, 1);
        Array.Fill(parent, -1);

        var maxIdx = 0;
        for (var i = 1; i < n; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (data[j] <= data[i] && dp[j] + 1 > dp[i])
                {
                    dp[i] = dp[j] + 1;
                    parent[i] = j;
                }
            }
            if (dp[i] > dp[maxIdx]) maxIdx = i;
        }

        var isNormal = new bool[n];
        for (var idx = maxIdx; idx != -1; idx = parent[idx])
            isNormal[idx] = true;

        var result = (int[])data.Clone();
        var iPos = 0;
        while (iPos < n)
        {
            if (isNormal[iPos])
            {
                iPos++;
                continue;
            }

            var jPos = iPos;
            while (jPos < n && !isNormal[jPos]) jPos++;
            var anomalyCount = jPos - iPos;

            int? leftVal = null;
            for (var k = iPos - 1; k >= 0; k--)
            {
                if (isNormal[k]) { leftVal = result[k]; break; }
            }
            int? rightVal = null;
            for (var k = jPos; k < n; k++)
            {
                if (isNormal[k]) { rightVal = result[k]; break; }
            }

            if (anomalyCount <= 2)
            {
                for (var k = iPos; k < jPos; k++)
                {
                    if (leftVal is null) result[k] = rightVal ?? 0;
                    else if (rightVal is null) result[k] = leftVal.Value;
                    else result[k] = (k - iPos + 1) <= (jPos - k) ? leftVal.Value : rightVal.Value;
                }
            }
            else if (leftVal is not null && rightVal is not null)
            {
                var step = (double)(rightVal.Value - leftVal.Value) / (anomalyCount + 1);
                for (var k = iPos; k < jPos; k++)
                    result[k] = (int)(leftVal.Value + step * (k - iPos + 1));
            }
            else if (leftVal is not null)
            {
                for (var k = iPos; k < jPos; k++) result[k] = leftVal.Value;
            }
            else if (rightVal is not null)
            {
                for (var k = iPos; k < jPos; k++) result[k] = rightVal.Value;
            }

            iPos = jPos;
        }
        return result;
    }

    private static List<NativeWorkerToken> Reconcile(string originalText, List<NativeWorkerToken> items)
    {
        if (items.Count == 0)
            return string.IsNullOrEmpty(originalText) ? [] : [new NativeWorkerToken(0, 0, originalText)];

        var reconciled = new List<NativeWorkerToken>(items.Count * 2);
        var currPtr = 0;
        var lastTs = items[0].Start;

        foreach (var item in items)
        {
            var (startPos, endPos) = FindTokenIndices(originalText, item.Text, currPtr);
            if (startPos != -1)
            {
                if (startPos > currPtr)
                    reconciled.Add(new NativeWorkerToken(lastTs, lastTs, originalText[currPtr..startPos]));
                reconciled.Add(new NativeWorkerToken(item.Start, item.End, originalText[startPos..endPos]));
                currPtr = endPos;
                lastTs = item.End;
            }
            else
            {
                reconciled.Add(item);
                lastTs = item.End;
            }
        }

        if (currPtr < originalText.Length)
            reconciled.Add(new NativeWorkerToken(lastTs, lastTs, originalText[currPtr..]));

        return reconciled;
    }

    private static (int Start, int End) FindTokenIndices(string text, string target, int startIndex)
    {
        if (target.Length == 0) return (-1, -1);
        var tPtr = 0;
        var firstMatch = -1;
        for (var i = startIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == target[tPtr])
            {
                if (tPtr == 0) firstMatch = i;
                tPtr++;
                if (tPtr == target.Length)
                    return (firstMatch, i + 1);
            }
            else if (IsKeptChar(ch) && firstMatch != -1)
            {
                i = firstMatch;
                firstMatch = -1;
                tPtr = 0;
            }
        }
        return (-1, -1);
    }

    public void Dispose()
    {
        _embeddings.Dispose();
        _llama.Dispose();
        _encoder.Dispose();
    }
}
