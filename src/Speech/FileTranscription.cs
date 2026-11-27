using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenTypeless.Speech;

public sealed record TranscriptionProgress(TimeSpan Processed, TimeSpan? Total)
{
    public double? Fraction => Total is { Ticks: > 0 } total
        ? Math.Clamp((double)Processed.Ticks / total.Ticks, 0, 1)
        : null;
}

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
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The media file could not be found.", fullPath);
        }

        var tools = FfmpegTools.Find(ffmpegPath)
            ?? throw new FileNotFoundException("Select an FFmpeg executable with ffprobe.exe in the same folder.");
        var duration = await ProbeDurationAsync(tools.FfprobePath, fullPath, cancellationToken).ConfigureAwait(false);
        progress?.Report(new TranscriptionProgress(TimeSpan.Zero, duration));

        using var ffmpeg = FfmpegTools.Start(tools.FfmpegPath,
            "-hide_banner", "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file,pipe", "-i", fullPath,
            "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-f", "f32le", "pipe:1");
        var diagnostics = ffmpeg.StandardError.ReadToEndAsync();
        try
        {
            var pcm = ffmpeg.StandardOutput.BaseStream;
            var buffer = new byte[(ChunkSamples + 1) * FrameSize];
            var bytesBuffered = 0;
            long samplesProcessed = 0;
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
                    throw new InvalidDataException("FFmpeg returned an incomplete audio sample.");
                }

                var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, bytesBuffered));
                var count = SpeechWindow.Split(samples, ChunkSamples);
                var offset = TimeSpan.FromSeconds((double)samplesProcessed / SampleRate);
                var chunkDuration = TimeSpan.FromSeconds((double)count / SampleRate);
                var window = samples[..count].ToArray();
                bytesBuffered -= count * FrameSize;
                buffer.AsSpan(count * FrameSize, bytesBuffered).CopyTo(buffer);

                await foreach (var segment in recognizer.RecognizeAsync(window, options, cancellationToken).ConfigureAwait(false))
                {
                    var start = segment.Start < TimeSpan.Zero ? TimeSpan.Zero : segment.Start;
                    var end = segment.End > chunkDuration ? chunkDuration : segment.End;
                    if (end > start)
                    {
                        yield return new SpeechSegment(start + offset, end + offset, segment.Text);
                    }
                }

                samplesProcessed += count;
                progress?.Report(new TranscriptionProgress(
                    TimeSpan.FromSeconds((double)samplesProcessed / SampleRate), duration));
            }

            await ffmpeg.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var error = await diagnostics.ConfigureAwait(false);
            if (ffmpeg.ExitCode != 0)
            {
                throw new InvalidDataException($"FFmpeg could not decode audio. {error.Trim()}".TrimEnd());
            }
            var processed = TimeSpan.FromSeconds((double)samplesProcessed / SampleRate);
            if (processed == TimeSpan.Zero)
            {
                throw new InvalidDataException("The media file contains no audio samples.");
            }
            progress?.Report(new TranscriptionProgress(processed, processed));
        }
        finally
        {
            FfmpegTools.Terminate(ffmpeg);
            await ffmpeg.WaitForExitAsync().ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
        }
    }

    public static async Task WriteSrtAsync(
        string path, IReadOnlyList<SpeechSegment> segments, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var writer = new StreamWriter(temporaryPath, false, new UTF8Encoding(false)))
            {
                var index = 1;
                foreach (var segment in segments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var text = segment.Text.Trim();
                    var start = Math.Max(0, segment.Start.Ticks / TimeSpan.TicksPerMillisecond);
                    var end = segment.End.Ticks / TimeSpan.TicksPerMillisecond;
                    if (end <= start || text.Length == 0)
                    {
                        continue;
                    }

                    await writer.WriteAsync(
                        FormattableString.Invariant($"{index++}\r\n{SrtTime(start)} --> {SrtTime(end)}\r\n{text}\r\n\r\n").AsMemory(),
                        cancellationToken).ConfigureAwait(false);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static string SrtTime(long milliseconds) => FormattableString.Invariant(
        $"{milliseconds / 3600000:00}:{milliseconds / 60000 % 60:00}:{milliseconds / 1000 % 60:00},{milliseconds % 1000:000}");

    private static async Task<TimeSpan?> ProbeDurationAsync(string executable, string path, CancellationToken cancellationToken)
    {
        using var probe = FfmpegTools.Start(executable, "-v", "error", "-protocol_whitelist", "file,pipe", "-select_streams", "a:0",
            "-show_entries", "stream=duration:format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", path);
        var output = probe.StandardOutput.ReadToEndAsync();
        var diagnostics = probe.StandardError.ReadToEndAsync();
        try
        {
            await probe.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (probe.ExitCode != 0)
            {
                return null;
            }
            foreach (var line in (await output.ConfigureAwait(false)).Split('\n'))
            {
                if (double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                    && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
                {
                    return TimeSpan.FromSeconds(seconds);
                }
            }
            return null;
        }
        finally
        {
            FfmpegTools.Terminate(probe);
            await probe.WaitForExitAsync().ConfigureAwait(false);
            await output.ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
        }
    }
}
