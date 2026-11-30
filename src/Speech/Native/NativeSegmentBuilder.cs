using System.Text;
using System.Text.RegularExpressions;

namespace LocalTypeless.Speech.Native;

public static partial class NativeSegmentBuilder
{
    private static readonly HashSet<string> ParaformerInitialisms = new(StringComparer.OrdinalIgnoreCase)
    {
        "AI", "API", "ASR", "CPU", "CSS", "CSV", "DNS", "GPU", "GPT", "HDMI", "HTML", "HTTP", "HTTPS",
        "IDE", "IP", "IPC", "JSON", "LAN", "OCR", "OS", "PDF", "RAM", "RGB", "SDK", "SRT", "SSH",
        "SSD", "TCP", "TLS", "UI", "UDP", "URL", "USB", "UTF", "UUID", "VGA", "VPN", "XML"
    };

    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z](?:\s+[A-Za-z])+(?![A-Za-z0-9_])")]
    private static partial Regex SpelledLettersRegex();

    [GeneratedRegex(@"[，,、；;：:。！？!?]+|\.(?=$|[^A-Za-z0-9_])")]
    private static partial Regex PunctuationBoundaryRegex();

    public static string NormalizeParaformerText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return SpelledLettersRegex().Replace(text, match =>
        {
            var compact = match.Value.Replace(" ", "");
            return ParaformerInitialisms.Contains(compact) ? compact.ToUpperInvariant() : match.Value;
        }).Trim();
    }

    public static NativeWorkerSegment[] BuildSentenceSegments(
        string text,
        IReadOnlyList<(string Word, double Start, double End)> intervals,
        double duration,
        double offset = 0.0)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (intervals.Count == 0)
            return [new NativeWorkerSegment(offset, offset + duration, text.Trim(), [])];

        var sourceChars = new StringBuilder();
        var sourceTokens = new List<int>();
        for (var i = 0; i < intervals.Count; i++)
        {
            foreach (var ch in intervals[i].Word)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    sourceChars.Append(char.ToLowerInvariant(ch));
                    sourceTokens.Add(i);
                }
            }
        }

        var textIndices = new List<int>();
        var targetChars = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                textIndices.Add(i);
                targetChars.Append(char.ToLowerInvariant(text[i]));
            }
        }

        var matchedTokens = MatchTokens(sourceChars.ToString(), sourceTokens, targetChars.ToString(), textIndices);
        if (matchedTokens.Count == 0)
        {
            var fallbackTokens = intervals
                .Select(x => new NativeWorkerToken(offset + Math.Clamp(x.Start, 0, duration), offset + Math.Clamp(x.End, 0, duration), x.Word))
                .ToArray();
            return [new NativeWorkerSegment(offset, offset + duration, text.Trim(), fallbackTokens)];
        }

        var timings = new Dictionary<int, (double Start, double End)>(matchedTokens.Count);
        foreach (var (textIdx, tokIdx) in matchedTokens)
            timings[textIdx] = (intervals[tokIdx].Start, intervals[tokIdx].End);

        var segments = new List<(double Start, double End, string Text, List<NativeWorkerToken> Tokens)>();
        var tokenSegments = new Dictionary<int, int>();
        var pending = "";

        foreach (var (first, last) in EnumerateSubtitleRanges(text, timings))
        {
            var sentence = text[first..last].Trim();
            if (sentence.Length == 0) continue;

            double? spanStart = null;
            double? spanEnd = null;
            for (var idx = first; idx < last; idx++)
            {
                if (timings.TryGetValue(idx, out var span))
                {
                    spanStart ??= span.Start;
                    spanEnd = span.End;
                }
            }

            if (spanStart is null || spanEnd is null)
            {
                if (segments.Count > 0)
                {
                    var prev = segments[^1];
                    segments[^1] = (prev.Start, prev.End, prev.Text + sentence, prev.Tokens);
                }
                else pending += sentence;
                continue;
            }

            var start = Math.Clamp(spanStart.Value, 0.0, duration);
            var end = Math.Clamp(spanEnd.Value, start, duration);
            if (end <= start)
            {
                if (segments.Count > 0)
                {
                    var prev = segments[^1];
                    segments[^1] = (prev.Start, prev.End, prev.Text + sentence, prev.Tokens);
                }
                else pending += sentence;
                continue;
            }

            var segIndex = segments.Count;
            for (var idx = first; idx < last; idx++)
            {
                if (matchedTokens.TryGetValue(idx, out var tokIdx))
                    tokenSegments.TryAdd(tokIdx, segIndex);
            }

            segments.Add((offset + start, offset + end, pending + sentence, []));
            pending = "";
        }

        if (segments.Count == 0)
        {
            var allTokens = intervals
                .Select(x => new NativeWorkerToken(offset + Math.Clamp(x.Start, 0, duration), offset + Math.Clamp(x.End, 0, duration), x.Word))
                .ToArray();
            return [new NativeWorkerSegment(offset, offset + duration, text.Trim(), allTokens)];
        }

        for (var i = 0; i < intervals.Count; i++)
        {
            var (word, s, e) = intervals[i];
            var start = offset + Math.Clamp(s, 0.0, duration);
            var end = Math.Max(start, offset + Math.Clamp(e, 0.0, duration));
            if (!tokenSegments.TryGetValue(i, out var segIdx))
            {
                segIdx = 0;
                for (var k = 0; k < segments.Count; k++)
                {
                    if (segments[k].Start <= start) segIdx = k;
                    else break;
                }
            }
            segments[segIdx].Tokens.Add(new NativeWorkerToken(start, end, word));
        }

        return segments
            .Select(s => new NativeWorkerSegment(s.Start, s.End, s.Text, s.Tokens.ToArray()))
            .ToArray();
    }

    private static IEnumerable<(int Start, int End)> EnumerateSubtitleRanges(
        string text,
        Dictionary<int, (double Start, double End)> timings)
    {
        var start = 0;
        foreach (Match boundary in PunctuationBoundaryRegex().Matches(text))
        {
            var end = boundary.Index + boundary.Length;
            var hardBreak = boundary.Value.IndexOfAny(['。', '！', '？', '.', '!', '?']) >= 0;
            if (!hardBreak)
            {
                double? firstTime = null;
                double? lastTime = null;
                for (var i = start; i < end; i++)
                {
                    if (timings.TryGetValue(i, out var span))
                    {
                        firstTime ??= span.Start;
                        lastTime = span.Start;
                    }
                }
                if (firstTime is null || lastTime is null || lastTime.Value - firstTime.Value < 4.0)
                    continue;
            }
            yield return (start, end);
            start = end;
        }
        if (start < text.Length)
            yield return (start, text.Length);
    }

    private static Dictionary<int, int> MatchTokens(
        string source,
        List<int> sourceTokens,
        string target,
        List<int> textIndices)
    {
        var matched = new Dictionary<int, int>();
        if (source.Length == 0 || target.Length == 0) return matched;

        var b2j = new Dictionary<char, List<int>>();
        for (var j = 0; j < target.Length; j++)
        {
            var ch = target[j];
            if (!b2j.TryGetValue(ch, out var list))
            {
                list = [];
                b2j[ch] = list;
            }
            list.Add(j);
        }

        var stack = new Stack<(int sLo, int sHi, int tLo, int tHi)>();
        stack.Push((0, source.Length, 0, target.Length));
        var j2len = new Dictionary<int, int>();
        var newJ2len = new Dictionary<int, int>();

        while (stack.Count > 0)
        {
            var (sLo, sHi, tLo, tHi) = stack.Pop();
            var bestI = sLo;
            var bestJ = tLo;
            var bestSize = 0;
            j2len.Clear();

            for (var i = sLo; i < sHi; i++)
            {
                newJ2len.Clear();
                if (b2j.TryGetValue(source[i], out var positions))
                {
                    foreach (var j in positions)
                    {
                        if (j < tLo) continue;
                        if (j >= tHi) break;
                        var k = j2len.TryGetValue(j - 1, out var prev) ? prev + 1 : 1;
                        newJ2len[j] = k;
                        if (k > bestSize)
                        {
                            bestI = i - k + 1;
                            bestJ = j - k + 1;
                            bestSize = k;
                        }
                    }
                }
                (j2len, newJ2len) = (newJ2len, j2len);
            }

            if (bestSize > 0)
            {
                for (var d = 0; d < bestSize; d++)
                    matched[textIndices[bestJ + d]] = sourceTokens[bestI + d];

                if (sLo < bestI && tLo < bestJ)
                    stack.Push((sLo, bestI, tLo, bestJ));
                if (bestI + bestSize < sHi && bestJ + bestSize < tHi)
                    stack.Push((bestI + bestSize, sHi, bestJ + bestSize, tHi));
            }
        }

        return matched;
    }
}
