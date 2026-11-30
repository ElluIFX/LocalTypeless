using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public enum SubtitleFormat { SubRip, Text, Timeline, MergedText }

public sealed record SavedTranscript(IReadOnlyList<SpeechSegment> Cues, IReadOnlyList<SpeechToken> Tokens, bool Realigned = false);

public static partial class SubtitleFile
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"^\s*(\d{1,3}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,3}):(\d{2}):(\d{2})[,.](\d{1,3})(?:\s.*)?$")]
    private static partial Regex SrtTimestampPattern();

    public static string Extension(SubtitleFormat format) => format switch
    {
        SubtitleFormat.Text => ".txt",
        SubtitleFormat.Timeline => ".json",
        SubtitleFormat.MergedText => ".merge.txt",
        _ => ".srt"
    };

    public static Task WriteAsync(string path, SubtitleFormat format, IReadOnlyList<SpeechSegment> cues,
        IReadOnlyList<SpeechToken> tokens, CancellationToken cancellationToken = default, bool overwrite = true) => format switch
    {
        SubtitleFormat.Text => FileTranscription.WriteTextAsync(path, cues, cancellationToken, overwrite),
        SubtitleFormat.Timeline => WriteTimelineAsync(path, cues, tokens, cancellationToken, overwrite),
        SubtitleFormat.MergedText => WriteMergedTextAsync(path, cues, cancellationToken, overwrite),
        _ => FileTranscription.WriteSrtAsync(path, cues, cancellationToken, overwrite)
    };

    public static async Task<SavedTranscript> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".srt")
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var cues = ParseSrt(text);
            return new(cues, []);
        }

        var timelinePath = Path.ChangeExtension(path, ".json");
        var document = await ReadTimelineAsync(timelinePath, cancellationToken).ConfigureAwait(false);
        var tokens = ReadTokens(document);
        if (extension == ".json" && document.Cues is { } savedCues)
            return new(ReadCues(savedCues), tokens);

        var textPath = Path.ChangeExtension(path, ".txt");
        if (!File.Exists(textPath)) throw new FileNotFoundException(L10n.Get("Core.TranscriptTextMissing"), textPath);
        if (tokens.Length == 0) throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"));
        var lines = await File.ReadAllLinesAsync(textPath, cancellationToken).ConfigureAwait(false);
        var realigned = RealignLines(lines, tokens);
        return new(realigned, tokens, Realigned: true);
    }

    internal static SpeechSegment[] ParseSrt(string content)
    {
        var normalized = content.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        var cues = new List<SpeechSegment>();
        var i = 0;

        while (i < rawLines.Length)
        {
            while (i < rawLines.Length && string.IsNullOrWhiteSpace(rawLines[i])) i++;
            if (i >= rawLines.Length) break;

            // Optional numeric sequence index
            if (int.TryParse(rawLines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
                i + 1 < rawLines.Length && SrtTimestampPattern().IsMatch(rawLines[i + 1]))
            {
                i++;
            }

            var match = SrtTimestampPattern().Match(rawLines[i]);
            if (!match.Success)
                throw new InvalidDataException(L10n.Get("Core.TranscriptCuesInvalid"));

            var start = ParseSrtTime(match, 1);
            var end = ParseSrtTime(match, 5);
            i++;

            var textLines = new List<string>();
            while (i < rawLines.Length && !string.IsNullOrWhiteSpace(rawLines[i]))
            {
                textLines.Add(rawLines[i]);
                i++;
            }

            var cueText = string.Join('\n', textLines).Trim();
            if (end <= start || string.IsNullOrWhiteSpace(cueText))
                throw new InvalidDataException(L10n.Get("Core.TranscriptCuesInvalid"));

            cues.Add(new SpeechSegment(start, end, cueText));
        }

        if (cues.Count == 0)
            throw new InvalidDataException(L10n.Get("Core.TranscriptCuesInvalid"));

        return cues.ToArray();
    }

    private static TimeSpan ParseSrtTime(Match match, int groupOffset)
    {
        var hours = int.Parse(match.Groups[groupOffset].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[groupOffset + 1].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[groupOffset + 2].Value, CultureInfo.InvariantCulture);
        var msText = match.Groups[groupOffset + 3].Value.PadRight(3, '0');
        var milliseconds = int.Parse(msText, CultureInfo.InvariantCulture);
        return new TimeSpan(0, hours, minutes, seconds, milliseconds);
    }

    internal static SpeechSegment[] RealignLines(string[] rawLines, SpeechToken[] tokens)
    {
        var sourceBuilder = new StringBuilder();
        var sourceIndices = new List<int>();
        for (var i = 0; i < tokens.Length; i++)
        {
            var norm = NormalizeAlphaNumeric(tokens[i].Text);
            sourceBuilder.Append(norm);
            for (var k = 0; k < norm.Length; k++)
                sourceIndices.Add(i);
        }

        var lines = rawLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        var targetParts = new string[lines.Length];
        var targetBuilder = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            targetParts[i] = NormalizeAlphaNumeric(lines[i]);
            targetBuilder.Append(targetParts[i]);
        }

        var source = sourceBuilder.ToString();
        var target = targetBuilder.ToString();
        if (source.Length == 0 || target.Length == 0)
            throw new InvalidDataException(L10n.Get("Core.TranscriptUnaligned"));

        var targetIndices = AlignCharacterIndices(source, target, sourceIndices);

        var cues = new List<SpeechSegment>(lines.Length);
        var offset = 0;
        var previousEnd = TimeSpan.Zero;
        for (var i = 0; i < lines.Length; i++)
        {
            var len = targetParts[i].Length;
            var firstToken = -1;
            var lastToken = -1;
            for (var k = 0; k < len; k++)
            {
                var idx = targetIndices[offset + k];
                if (idx >= 0)
                {
                    if (firstToken < 0) firstToken = idx;
                    lastToken = idx;
                }
            }
            offset += len;

            if (firstToken < 0)
                throw new InvalidDataException(L10n.Get("Core.TranscriptUnaligned"));

            var start = tokens[firstToken].Start > previousEnd ? tokens[firstToken].Start : previousEnd;
            var end = tokens[lastToken].End;
            if (end <= start)
                throw new InvalidDataException(L10n.Get("Core.TranscriptUnaligned"));

            cues.Add(new SpeechSegment(start, end, lines[i]));
            previousEnd = end;
        }

        return cues.ToArray();
    }

    private static string NormalizeAlphaNumeric(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static int[] AlignCharacterIndices(string source, string target, List<int> sourceIndices)
    {
        var result = new int[target.Length];
        if (source == target)
        {
            sourceIndices.CopyTo(result);
            return result;
        }

        Array.Fill(result, -1);

        var prefix = 0;
        var minLen = Math.Min(source.Length, target.Length);
        while (prefix < minLen && source[prefix] == target[prefix])
        {
            result[prefix] = sourceIndices[prefix];
            prefix++;
        }

        var suffix = 0;
        while (suffix < minLen - prefix &&
            source[source.Length - 1 - suffix] == target[target.Length - 1 - suffix])
        {
            result[target.Length - 1 - suffix] = sourceIndices[source.Length - 1 - suffix];
            suffix++;
        }

        var sMidStart = prefix;
        var sMidEnd = source.Length - suffix;
        var tMidStart = prefix;
        var tMidEnd = target.Length - suffix;

        if (sMidStart < sMidEnd && tMidStart < tMidEnd)
        {
            var b2j = new Dictionary<char, List<int>>();
            for (var j = tMidStart; j < tMidEnd; j++)
            {
                var ch = target[j];
                if (!b2j.TryGetValue(ch, out var list))
                {
                    list = [];
                    b2j[ch] = list;
                }
                list.Add(j);
            }

            // Recursive longest-contiguous-block matching (matches Python difflib.SequenceMatcher)
            var stack = new Stack<(int sLo, int sHi, int tLo, int tHi)>();
            stack.Push((sMidStart, sMidEnd, tMidStart, tMidEnd));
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
                    for (var k = 0; k < bestSize; k++)
                        result[bestJ + k] = sourceIndices[bestI + k];

                    if (sLo < bestI && tLo < bestJ)
                        stack.Push((sLo, bestI, tLo, bestJ));
                    if (bestI + bestSize < sHi && bestJ + bestSize < tHi)
                        stack.Push((bestI + bestSize, sHi, bestJ + bestSize, tHi));
                }
            }
        }

        return result;
    }

    private static Task WriteTimelineAsync(string path, IReadOnlyList<SpeechSegment> cues, IReadOnlyList<SpeechToken> tokens,
        CancellationToken cancellationToken, bool overwrite) => FileTranscription.WriteOutputAsync(path, stream =>
    {
        var timeline = new TimelineDocument(
            tokens.Select(token => token.Start.TotalSeconds).ToArray(),
            tokens.Select(token => token.Text).ToArray(),
            tokens.Select(token => token.End.TotalSeconds).ToArray(),
            cues.Select(cue => new TimedText(cue.Start.TotalSeconds, cue.End.TotalSeconds, cue.Text)).ToArray());
        return JsonSerializer.SerializeAsync(stream, timeline, JsonOptions, cancellationToken);
    }, cancellationToken, overwrite);

    private static Task WriteMergedTextAsync(string path, IReadOnlyList<SpeechSegment> cues,
        CancellationToken cancellationToken, bool overwrite) => FileTranscription.WriteOutputAsync(path, async stream =>
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        char? previous = null;
        foreach (var cue in cues)
        {
            var text = string.Join(' ', cue.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length == 0) continue;
            if (previous is < '\u3000' && text[0] < '\u3000' && !char.IsPunctuation(text[0]))
                await writer.WriteAsync(" ".AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
            previous = text[^1];
        }
        await writer.WriteLineAsync(ReadOnlyMemory<char>.Empty, cancellationToken).ConfigureAwait(false);
    }, cancellationToken, overwrite);

    private static async Task<TimelineDocument> ReadTimelineAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(L10n.Get("Core.TranscriptTimelineMissing"), path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        try
        {
            return await JsonSerializer.DeserializeAsync<TimelineDocument>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"));
        }
        catch (JsonException ex) { throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"), ex); }
    }

    private static SpeechToken[] ReadTokens(TimelineDocument document)
    {
        if (document.Timestamps is not { } starts || document.Tokens is not { } texts || starts.Length != texts.Length ||
            document.EndTimestamps is { } ends && ends.Length != starts.Length)
            throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"));

        var tokens = new SpeechToken[texts.Length];
        for (var index = 0; index < texts.Length; index++)
        {
            var start = starts[index];
            var next = index + 1 < starts.Length ? starts[index + 1] : start + .2;
            var end = document.EndTimestamps is { } endTimes ? endTimes[index] : Math.Min(start + .2, next);
            if (string.IsNullOrWhiteSpace(texts[index]) || end < start || index > 0 && start < starts[index - 1])
                throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"));
            tokens[index] = new(ToTime(start), ToTime(end), texts[index]);
        }
        return tokens;
    }

    private static SpeechSegment[] ReadCues(IEnumerable<TimedText> records) => records.Select(cue =>
    {
        if (cue is null || cue.End <= cue.Start || string.IsNullOrWhiteSpace(cue.Text))
            throw new InvalidDataException(L10n.Get("Core.TranscriptCuesInvalid"));
        return new SpeechSegment(ToTime(cue.Start), ToTime(cue.End), cue.Text);
    }).ToArray();

    private static TimeSpan ToTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
            throw new InvalidDataException(L10n.Get("Core.TranscriptTimelineInvalid"));
        return TimeSpan.FromSeconds(seconds);
    }

    private sealed record TimedText(double Start, double End, string Text);
    private sealed record TimelineDocument(double[]? Timestamps, string[]? Tokens, double[]? EndTimestamps, TimedText[]? Cues);
}
