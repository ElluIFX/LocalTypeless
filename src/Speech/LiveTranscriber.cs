using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using LocalTypeless.Core;
using WebRtcVadSharp;

namespace LocalTypeless.Speech;

public sealed record LiveTranscriptUpdate(long Id, SpeechSegment? Segment, bool IsFinal);

public sealed class LiveTranscriber(ISpeechRecognizer recognizer, LiveTranscriptionSettings settings)
{
    private const int SampleRate = LiveAudioCapture.SampleRate;
    private const int FrameSamples = LiveAudioCapture.FrameSamples;
    private const int LeadFrames = 21;
    private const int VoiceFrames = 3;
    private const int TailSamples = SampleRate * 300 / 1000;
    private const int OverlapSamples = SampleRate;
    private const int MinimumPreviewSamples = SampleRate * 900 / 1000;
    private const int MaximumQueuedSamples = SampleRate * 35;
    private const int MaximumOverlapCharacters = 64;
    private static readonly char[] OverlapSeparators = [' ', '\t', '　', ',', '，', '、', '.', '。', '!', '！', '?', '？', ':', '：', ';', '；', '…'];
    private static readonly Regex ShortWord = new(@"\b[A-Za-z]{1,3}\b", RegexOptions.CultureInvariant);

    public async Task TranscribeAsync(IAsyncEnumerable<LiveAudioFrame> input, SpeechOptions options,
        Action<LiveTranscriptUpdate> publish, Action<LiveAudioFrame>? monitor = null,
        CancellationToken cancellationToken = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = lifetime.Token;
        var queue = Channel.CreateUnbounded<Utterance>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var decodeLimit = ConfigurableSpeechRecognizer.GetMaximumWindowSamples(options.Settings ?? new LocalSpeechSettings());
        var segmentLimit = Math.Min(settings.SegmentLimitSeconds * SampleRate, decodeLimit - 2 * OverlapSamples);
        var pauseSamples = settings.SegmentPauseMilliseconds * SampleRate / 1000;
        var backlogLimit = Math.Max(MaximumQueuedSamples, 2 * (segmentLimit + 2 * OverlapSamples));
        var hotwordPrompt = options.PreferredTerms is { Count: > 1 } terms
            ? TextSignature("Technical terms: " + string.Join(", ", terms)) : null;
        int queuedSamples = 0, previewPending = 0, previewInterval = MinimumPreviewSamples;
        long finalized = 0;
        var recognize = RecognizeAsync();
        var capture = CollectAsync();
        await Task.WhenAll(capture, recognize).ConfigureAwait(false);

        async Task CollectAsync()
        {
            var vadFrame = new short[FrameSamples];
            var lead = new Queue<LiveAudioFrame>(LeadFrames);
            var samples = new List<float>(segmentLimit + 2 * OverlapSamples);
            long id = 0, windowStart = 0, speechStart = 0, speechEnd = 0;
            var voiced = 0;
            long nextPreview = 0;
            var hasLeftContext = false;
            try
            {
                using var vad = new WebRtcVad { OperatingMode = OperatingMode.Aggressive };
                await foreach (var frame in input.WithCancellation(token).ConfigureAwait(false))
                {
                    monitor?.Invoke(frame);
                    ConvertFrame(frame.Samples, vadFrame);
                    var hasVoice = vad.HasSpeech(vadFrame, WebRtcVadSharp.SampleRate.Is16kHz, FrameLength.Is20ms);
                    var end = frame.StartSample + frame.Samples.Length;
                    if (lead.Count == LeadFrames) lead.Dequeue();
                    lead.Enqueue(frame);
                    if (samples.Count == 0)
                    {
                        voiced = hasVoice ? voiced + 1 : 0;
                        if (voiced < VoiceFrames) continue;

                        id++;
                        windowStart = lead.Peek().StartSample;
                        speechStart = Math.Max(windowStart, end - VoiceFrames * FrameSamples);
                        speechEnd = end;
                        foreach (var buffered in lead) samples.AddRange(buffered.Samples);
                        nextPreview = speechStart + MinimumPreviewSamples;
                        hasLeftContext = false;
                    }
                    else
                    {
                        samples.AddRange(frame.Samples);
                        if (hasVoice) speechEnd = end;
                    }

                    var pause = end - speechEnd >= pauseSamples;
                    SplitAtLimit(end, flush: pause);
                    if (pause)
                    {
                        FinalizeUtterance();
                        continue;
                    }
                    if (speechEnd >= nextPreview && Volatile.Read(ref queuedSamples) == 0 &&
                        Interlocked.CompareExchange(ref previewPending, 1, 0) == 0)
                    {
                        nextPreview = end + Volatile.Read(ref previewInterval);
                        queue.Writer.TryWrite(new Utterance(id, speechStart, Math.Min(speechEnd, speechStart + segmentLimit),
                            AudioThrough(speechEnd + TailSamples), hasLeftContext, false));
                    }
                }
            }
            finally
            {
                try
                {
                    if (!token.IsCancellationRequested && Volatile.Read(ref queuedSamples) <= backlogLimit)
                    {
                        SplitAtLimit(windowStart + samples.Count, flush: true);
                        FinalizeUtterance();
                    }
                }
                finally { queue.Writer.TryComplete(); }
            }

            void FinalizeUtterance()
            {
                if (samples.Count == 0) return;
                var window = new Utterance(id, speechStart, speechEnd,
                    AudioThrough(speechEnd + TailSamples), hasLeftContext, true);
                samples.Clear();
                voiced = 0;
                EnqueueFinal(window);
            }

            void SplitAtLimit(long availableThrough, bool flush)
            {
                while (samples.Count != 0 && speechEnd > speechStart + segmentLimit &&
                    (flush || availableThrough >= speechStart + segmentLimit + OverlapSamples))
                    SplitUtterance();
            }

            void SplitUtterance()
            {
                var limit = (int)(speechStart + segmentLimit - windowStart);
                var boundary = windowStart + SpeechWindow.Split(CollectionsMarshal.AsSpan(samples), limit, FrameSamples, SampleRate);
                var window = new Utterance(id, speechStart, boundary,
                    AudioThrough(Math.Min(boundary + OverlapSamples, speechEnd + TailSamples)), hasLeftContext, true);

                // Decode the boundary in both windows while keeping their exported intervals disjoint.
                var keepFrom = Math.Max(windowStart, boundary - OverlapSamples);
                samples.RemoveRange(0, (int)(keepFrom - windowStart));
                windowStart = keepFrom;
                speechStart = boundary;
                hasLeftContext = true;
                id++;
                nextPreview = speechStart + MinimumPreviewSamples;
                EnqueueFinal(window);
            }

            float[] AudioThrough(long sample)
            {
                var count = (int)Math.Min(Math.Min(samples.Count, decodeLimit), sample - windowStart);
                return CollectionsMarshal.AsSpan(samples)[..count].ToArray();
            }

            void EnqueueFinal(Utterance window)
            {
                Interlocked.Exchange(ref finalized, window.Id);
                var backlog = Interlocked.Add(ref queuedSamples, window.Audio.Length);
                queue.Writer.TryWrite(window);
                if (backlog > backlogLimit) throw new IOException(L10n.Get("Desktop.LiveBacklogLimit"));
            }
        }

        async Task RecognizeAsync()
        {
            var previous = "";
            try
            {
                await foreach (var window in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        if (!window.IsFinal && (window.Id <= Interlocked.Read(ref finalized) || Volatile.Read(ref queuedSamples) > 0))
                            continue;
                        var value = await DecodeAsync(window.Audio, options).ConfigureAwait(false);
                        if (hotwordPrompt is not null && value.StartsWith("Technical terms", StringComparison.OrdinalIgnoreCase) &&
                            TextSignature(value) == hotwordPrompt)
                        {
                            value = window.IsFinal
                                ? await DecodeAsync(window.Audio, options with { PreferredTerms = null }).ConfigureAwait(false) : "";
                        }
                        var text = window.HasLeftContext ? TrimOverlap(previous, value) : value;
                        if (window.IsFinal) previous = value;
                        if (window.IsFinal || window.Id > Interlocked.Read(ref finalized) && text.Length != 0)
                            publish(new LiveTranscriptUpdate(window.Id, text.Length == 0 ? null : new SpeechSegment(
                                TimeSpan.FromSeconds((double)window.Start / SampleRate),
                                TimeSpan.FromSeconds((double)window.End / SampleRate), text), window.IsFinal));
                    }
                    finally
                    {
                        if (window.IsFinal) Interlocked.Add(ref queuedSamples, -window.Audio.Length);
                        else
                        {
                            Volatile.Write(ref previewInterval, (int)Math.Clamp(clock.Elapsed.TotalSeconds * SampleRate * 1.8,
                                MinimumPreviewSamples, SampleRate * 3));
                            Volatile.Write(ref previewPending, 0);
                        }
                    }
                }
            }
            catch
            {
                lifetime.Cancel();
                throw;
            }
        }

        async Task<string> DecodeAsync(float[] audio, SpeechOptions decodeOptions)
        {
            var text = new StringBuilder();
            await foreach (var segment in recognizer.RecognizeAsync(audio, decodeOptions, token).ConfigureAwait(false))
            {
                if (segment.Text.Length == 0) continue;
                if (text.Length > 0 && text[^1] < '\u3000' && segment.Text[0] < '\u3000' &&
                    !char.IsWhiteSpace(text[^1]) && !char.IsPunctuation(segment.Text[0])) text.Append(' ');
                text.Append(segment.Text);
            }
            return text.ToString().ReplaceLineEndings(" ").Trim();
        }
    }

    private static string TextSignature(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static string TrimOverlap(string previous, string current)
    {
        if (previous.Length == 0 || current.Length == 0) return current;
        var tail = GetLetterPositions(previous);
        var head = GetLetterPositions(current);
        if (tail.Length == 0 || head.Length == 0) return current;
        var (_, end) = MatchOverlap(previous, tail, current, head, minimum: 2);
        if (end > 0) return current[end..].TrimStart(OverlapSeparators);

        // A decoder can omit a short word from its leading context. Keep that word in the
        // earlier cue, and require matching text on both sides before removing the duplicate.
        foreach (Match word in ShortWord.Matches(previous, Math.Max(0, previous.Length - 2 * MaximumOverlapCharacters)))
        {
            if (word.Index + word.Length > tail[^1]) continue;
            var alternative = previous.Remove(word.Index, word.Length);
            var match = MatchOverlap(alternative, GetLetterPositions(alternative), current, head, minimum: 10);
            if (match.Start < word.Index) end = Math.Max(end, match.End);
        }
        return end > 0 ? current[end..].TrimStart(OverlapSeparators) : current;
    }

    private static (int Start, int End) MatchOverlap(string previous, int[] tail, string current, int[] head, int minimum)
    {
        var maximum = Math.Min(MaximumOverlapCharacters, Math.Min(tail.Length, head.Length));
        for (var length = maximum; length >= minimum; length--)
        {
            var first = tail.Length - length;
            var after = head[length - 1] + 1;
            if (!IsWordBoundary(previous, tail[first]) || !IsWordBoundary(current, after)) continue;
            var index = 0;
            while (index < length && char.ToUpperInvariant(previous[tail[first + index]]) == char.ToUpperInvariant(current[head[index]]))
                index++;
            if (index == length) return (tail[first], after);
        }
        return default;
    }

    private static int[] GetLetterPositions(string text) =>
        Enumerable.Range(0, text.Length).Where(i => char.IsLetterOrDigit(text[i])).ToArray();

    private static bool IsWordBoundary(string text, int index) => index == 0 || index == text.Length ||
        !IsWordChar(text[index - 1]) || !IsWordChar(text[index]) ||
        IsCjkLetter(text[index - 1]) || IsCjkLetter(text[index]);

    private static bool IsWordChar(char value) => char.IsLetterOrDigit(value) || value is '\'' or '’' or '-';

    private static bool IsCjkLetter(char value) => value is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    private static void ConvertFrame(ReadOnlySpan<float> samples, Span<short> frame)
    {
        for (var i = 0; i < samples.Length; i++)
            frame[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
        frame[samples.Length..].Clear();
    }

    private sealed record Utterance(long Id, long Start, long End, float[] Audio, bool HasLeftContext, bool IsFinal);
}
