using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public sealed record TranscriptionProgress(TimeSpan Processed, TimeSpan? Total)
{
    public double? Fraction => Total is { Ticks: > 0 } total
        ? Math.Clamp((double)Processed.Ticks / total.Ticks, 0, 1)
        : null;
}

public sealed class MediaWithoutAudioException() : IOException(L10n.Get("Core.MediaWithoutAudio"));

public sealed class FileTranscription(ISpeechRecognizer recognizer)
{
    private const int SampleRate = 16000;
    private const int ChunkSamples = 18 * SampleRate;
    private const int FrameSize = sizeof(float);

    public async IAsyncEnumerable<SpeechSegment> TranscribeAsync(
        string path,
        SpeechOptions options,
        IProgress<TranscriptionProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        string? ffmpegPath = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(L10n.Get("Core.MediaNotFound"), fullPath);
        }

        var tools = FfmpegTools.Find(ffmpegPath)
            ?? throw new FileNotFoundException(L10n.Get("Core.FfmpegPairRequired"));
        var (audioOffset, duration) = await ProbeTimingAsync(tools.FfprobePath, fullPath, cancellationToken).ConfigureAwait(false);
        progress?.Report(new TranscriptionProgress(TimeSpan.Zero, duration));

        using var ffmpeg = FfmpegTools.Start(tools.FfmpegPath,
            "-hide_banner", "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file,pipe", "-i", fullPath,
            "-map", "0:a:0", "-vn", "-af", "aresample=async=1",
            "-ac", "1", "-ar", "16000", "-f", "f32le", "pipe:1");
        var diagnostics = ffmpeg.StandardError.ReadToEndAsync();
        try
        {
            var pcm = ffmpeg.StandardOutput.BaseStream;
            var buffer = new byte[(ChunkSamples + 1) * FrameSize];
            var bytesBuffered = 0;
            long samplesProcessed = 0;
            var cues = new SubtitleCueBuffer();
            while (true)
            {
                var bytesRead = await pcm.ReadAtLeastAsync(buffer.AsMemory(bytesBuffered),
                    buffer.Length - bytesBuffered, false, cancellationToken).ConfigureAwait(false);
                bytesBuffered += bytesRead;
                if (bytesBuffered == 0)
                {
                    break;
                }
                if (bytesBuffered % FrameSize != 0)
                {
                    throw new InvalidDataException(L10n.Get("Core.IncompleteAudioSample"));
                }

                var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, bytesBuffered));
                var count = SpeechWindow.Split(samples, ChunkSamples);
                var offset = audioOffset + TimeSpan.FromSeconds((double)samplesProcessed / SampleRate);
                var chunkDuration = TimeSpan.FromSeconds((double)count / SampleRate);
                var window = samples[..count].ToArray();
                bytesBuffered -= count * FrameSize;
                buffer.AsSpan(count * FrameSize, bytesBuffered).CopyTo(buffer);

                await foreach (var segment in recognizer.RecognizeAsync(
                    window, options with { Task = SpeechTask.File }, cancellationToken).ConfigureAwait(false))
                {
                    var start = segment.Start < TimeSpan.Zero ? TimeSpan.Zero : segment.Start;
                    var end = segment.End > chunkDuration ? chunkDuration : segment.End;
                    if (end > start && !string.IsNullOrWhiteSpace(segment.Text))
                    {
                        progress?.Report(new TranscriptionProgress(end + offset, duration));
                        var cue = new SpeechSegment(start + offset, end + offset, segment.Text.Trim())
                        {
                            Tokens = segment.Tokens.Select(token => token with
                            {
                                Start = token.Start + offset,
                                End = token.End + offset
                            }).ToArray()
                        };
                        if (cues.Append(cue) is { } ready) yield return ready;
                    }
                }

                samplesProcessed += count;
                if (cues.FlushAfterSilence(offset + chunkDuration) is { } tail) yield return tail;
                progress?.Report(new TranscriptionProgress(
                    audioOffset + TimeSpan.FromSeconds((double)samplesProcessed / SampleRate), duration));
            }

            await ffmpeg.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var error = await diagnostics.ConfigureAwait(false);
            if (ffmpeg.ExitCode != 0)
            {
                throw new InvalidDataException(L10n.Get("Core.FfmpegFailed", error.Trim()).TrimEnd());
            }
            if (samplesProcessed == 0)
            {
                throw new MediaWithoutAudioException();
            }
            if (cues.Flush() is { } last) yield return last;
            var processed = audioOffset + TimeSpan.FromSeconds((double)samplesProcessed / SampleRate);
            progress?.Report(new TranscriptionProgress(processed, processed));
        }
        finally
        {
            FfmpegTools.Terminate(ffmpeg);
            await ffmpeg.WaitForExitAsync().ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
        }
    }

    public static Task WriteSrtAsync(
        string path, IReadOnlyList<SpeechSegment> segments, CancellationToken cancellationToken = default, bool overwrite = true) =>
        WriteTranscriptAsync(path, segments, plainText: false, cancellationToken, overwrite);

    public static Task WriteTextAsync(
        string path, IReadOnlyList<SpeechSegment> segments, CancellationToken cancellationToken = default, bool overwrite = true) =>
        WriteTranscriptAsync(path, segments, plainText: true, cancellationToken, overwrite);

    private static Task WriteTranscriptAsync(string path, IReadOnlyList<SpeechSegment> segments,
        bool plainText, CancellationToken cancellationToken, bool overwrite) => WriteOutputAsync(path, async stream =>
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        var index = 1;
        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = segment.Text.Trim();
            if (text.Length == 0) continue;
            if (plainText)
            {
                await writer.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
                continue;
            }
            var start = Math.Max(0, segment.Start.Ticks / TimeSpan.TicksPerMillisecond);
            var end = segment.End.Ticks / TimeSpan.TicksPerMillisecond;
            if (end <= start) continue;
            await writer.WriteAsync(
                FormattableString.Invariant($"{index++}\r\n{SrtTime(start)} --> {SrtTime(end)}\r\n{text}\r\n\r\n").AsMemory(),
                cancellationToken).ConfigureAwait(false);
        }
    }, cancellationToken, overwrite);

    internal static async Task WriteOutputAsync(string path, Func<FileStream, Task> write,
        CancellationToken cancellationToken, bool overwrite)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, options: FileOptions.Asynchronous))
                await write(stream).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static string SrtTime(long milliseconds) => FormattableString.Invariant(
        $"{milliseconds / 3600000:00}:{milliseconds / 60000 % 60:00}:{milliseconds / 1000 % 60:00},{milliseconds % 1000:000}");

    private static async Task<(TimeSpan AudioOffset, TimeSpan? Duration)> ProbeTimingAsync(
        string executable, string path, CancellationToken cancellationToken)
    {
        using var probe = FfmpegTools.Start(executable, "-v", "error", "-protocol_whitelist", "file,pipe", "-select_streams", "a:0",
            "-show_entries", "stream=index,start_time,duration:format=start_time,duration", "-of", "json", path);
        var output = probe.StandardOutput.ReadToEndAsync();
        var diagnostics = probe.StandardError.ReadToEndAsync();
        try
        {
            await probe.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (probe.ExitCode != 0)
            {
                var error = await diagnostics.ConfigureAwait(false);
                throw new InvalidDataException(L10n.Get("Core.FfprobeFailed", error.Trim()).TrimEnd());
            }
            using var info = JsonDocument.Parse(await output.ConfigureAwait(false));
            var root = info.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
            {
                throw new MediaWithoutAudioException();
            }

            root.TryGetProperty("format", out var format);
            var audio = streams[0];
            var mediaStart = MediaTime(format, "start_time") ?? TimeSpan.Zero;
            var audioStart = MediaTime(audio, "start_time") ?? mediaStart;
            var audioOffset = TimeSpan.FromSeconds(Math.Max(0, audioStart.TotalSeconds - mediaStart.TotalSeconds));
            var audioDuration = MediaTime(audio, "duration");
            if (audioDuration is { } knownAudioDuration && knownAudioDuration > TimeSpan.Zero)
            {
                return (audioOffset, knownAudioDuration + audioOffset);
            }
            var mediaDuration = MediaTime(format, "duration");
            return (audioOffset, mediaDuration > TimeSpan.Zero ? mediaDuration : null);
        }
        finally
        {
            FfmpegTools.Terminate(probe);
            await probe.WaitForExitAsync().ConfigureAwait(false);
            await output.ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
        }
    }

    private static TimeSpan? MediaTime(JsonElement media, string property)
    {
        if (media.ValueKind == JsonValueKind.Object && media.TryGetProperty(property, out var value)
            && double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds)
        {
            return TimeSpan.FromSeconds(seconds);
        }
        return null;
    }
}
