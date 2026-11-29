using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenTypeless.Core;

namespace OpenTypeless.Speech;

public enum SubtitleFormat { SubRip, Text, Timeline, MergedText }

public sealed record SavedTranscript(IReadOnlyList<SpeechSegment> Cues, IReadOnlyList<SpeechToken> Tokens, bool Realigned = false);

public static class SubtitleFile
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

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
            var cues = await RunTextToolAsync(new { action = "readSrt", text }, cancellationToken).ConfigureAwait(false);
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
        var realigned = await RunTextToolAsync(new
        {
            action = "realign",
            lines,
            tokens = tokens.Select(token => new TimedText(token.Start.TotalSeconds, token.End.TotalSeconds, token.Text)).ToArray()
        }, cancellationToken).ConfigureAwait(false);
        return new(realigned, tokens, Realigned: true);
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

    private static async Task<SpeechSegment[]> RunTextToolAsync<T>(T request, CancellationToken cancellationToken)
    {
        var runtime = Path.Combine(PortableResources.DirectoryPath, "SpeechRuntime");
        var executable = Path.Combine(runtime, "python.exe");
        var script = Path.Combine(runtime, "subtitle_alignment.py");
        if (!File.Exists(executable) || !File.Exists(script))
            throw new FileNotFoundException(L10n.Get("Core.TranscriptToolMissing"));
        var settings = new ProcessStartInfo(executable)
        {
            WorkingDirectory = runtime,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        settings.ArgumentList.Add("-X");
        settings.ArgumentList.Add("utf8");
        settings.ArgumentList.Add(script);
        using var process = Process.Start(settings) ?? throw new InvalidOperationException(L10n.Get("Core.TranscriptToolMissing"));
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, request, JsonOptions, cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var response = process.ExitCode == 0
                ? JsonSerializer.Deserialize<TextToolResponse>(await output.ConfigureAwait(false), JsonOptions) : null;
            if (response?.Cues is { } cues) return ReadCues(cues);
            throw new InvalidDataException(L10n.Get(response?.Error == "unaligned" ? "Core.TranscriptUnaligned" : "Core.TranscriptCuesInvalid"));
        }
        finally
        {
            FfmpegTools.Terminate(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            await output.ConfigureAwait(false);
            await error.ConfigureAwait(false);
        }
    }

    private sealed record TimedText(double Start, double End, string Text);
    private sealed record TimelineDocument(double[]? Timestamps, string[]? Tokens, double[]? EndTimestamps, TimedText[]? Cues);
    private sealed record TextToolResponse(TimedText[]? Cues, string? Error);
}
