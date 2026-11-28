using System.Globalization;
using OpenTypeless.Core;
using OpenTypeless.Speech;

if (args is ["--model-import", var sourceRoot])
{
    await ModelImportChecks.RunAsync(sourceRoot);
    return;
}

if (args is ["--mic"])
{
    using var microphone = new MicrophoneRecorder();
    var levelUpdates = 0;
    microphone.LevelChanged += _ => Interlocked.Increment(ref levelUpdates);
    for (var capture = 1; capture <= 2; capture++)
    {
        var previousUpdates = Volatile.Read(ref levelUpdates);
        microphone.Start();
        await Task.Delay(750);
        var samples = await microphone.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (samples.Length < 8000 || Volatile.Read(ref levelUpdates) == previousUpdates)
        {
            throw new InvalidOperationException("Microphone capture or level updates are missing.");
        }
        Console.WriteLine($"Capture {capture}: {samples.Length} microphone samples at 16 kHz.");
    }
    return;
}

var fileErrors = args.Length is 5 or 6 && args[2] == "--media-errors";
var forceCpu = args.Length == 3 && args[2] == "--cpu";
if (args.Length != 2 && !forceCpu && !fileErrors)
{
    throw new ArgumentException("Supply a spoken media fixture, a longer fixture for cancellation, and optionally --cpu or --media-errors followed by invalid media, a video without audio, and an expected minimum first-cue start in seconds.");
}

var models = new SpeechModelStore(Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_MODELS"));
var settings = new LocalSpeechSettings
{
    ModelId = Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_MODEL_ID") ?? LocalSpeechSettings.DefaultModelId,
    OnnxProvider = forceCpu ? "CPU" : Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_PROVIDER") ?? "CPU",
    UseGpu = !forceCpu && Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_VULKAN") == "1"
};
if (!models.IsReady(settings.ModelId, SpeechTask.File))
{
    throw new InvalidOperationException($"Install {settings.ModelId} and its subtitle dependencies in {models.RootPath}.");
}

using var speech = new ConfigurableSpeechRecognizer(models, () => settings,
    Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_RUNTIME"));
if (Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_PCM") is { Length: > 0 } fixture)
{
    var bytes = await File.ReadAllBytesAsync(fixture);
    if (bytes.Length is 0 or > 16000 * sizeof(float) * 24 || bytes.Length % sizeof(float) != 0)
        throw new InvalidDataException("Expected up to 24 seconds of 16 kHz mono float PCM.");
    var samples = new float[bytes.Length / sizeof(float)];
    Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
    var transcript = new System.Text.StringBuilder();
    await foreach (var segment in speech.RecognizeAsync(samples, new SpeechOptions(Task: SpeechTask.Dictation)))
        transcript.Append(segment.Text);
    var text = transcript.ToString();
    var expected = Environment.GetEnvironmentVariable("OPENTYPELESS_TEST_EXPECT_TEXT");
    if (string.IsNullOrWhiteSpace(text) || expected is { Length: > 0 } && !text.Contains(expected, StringComparison.Ordinal))
        throw new InvalidDataException($"Unexpected dictation for {settings.ModelId}: {text}");
    Console.WriteLine($"Dictation ({speech.RuntimeName}): {text}");
}
var files = new FileTranscription(speech);
if (fileErrors)
{
    await ExpectFileError<InvalidDataException>(args[3]);
    await ExpectFileError<MediaWithoutAudioException>(args[4]);
    await ExpectFileError<FileNotFoundException>(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mp4"));
}

var progress = new ObservedProgress();
var segments = new List<SpeechSegment>();
await foreach (var segment in files.TranscribeAsync(args[0], new SpeechOptions(), progress))
{
    if (progress.Updates.Count == 0 || progress.Updates[^1].Processed < segment.End)
    {
        throw new InvalidOperationException("Progress must cover each displayed subtitle cue.");
    }
    Console.WriteLine($"[{segment.Start:g}–{segment.End:g}] {segment.Text}");
    segments.Add(segment);
}

if (segments.Count == 0 || segments.Any(segment => segment.End <= segment.Start)
    || progress.Updates.Count < 3 || progress.Updates[^1].Fraction != 1)
{
    throw new InvalidOperationException("Recognition, timestamps, or completion progress is missing.");
}
if (args.Length == 6 && segments[0].Start.TotalSeconds < double.Parse(args[5], CultureInfo.InvariantCulture))
{
    throw new InvalidOperationException("The first subtitle cue precedes the start of the audio track.");
}

var srt = Path.GetTempFileName();
try
{
    await FileTranscription.WriteSrtAsync(srt, segments);
    var subtitles = await File.ReadAllTextAsync(srt);
    if (!subtitles.Contains(" --> ", StringComparison.Ordinal)
        || !subtitles.Contains(segments[0].Text, StringComparison.Ordinal))
    {
        throw new InvalidDataException("The exported subtitles are missing the recognized cue.");
    }
}
finally
{
    File.Delete(srt);
}

using var cancel = new CancellationTokenSource();
var firstCueReceived = false;
try
{
    await foreach (var segment in files.TranscribeAsync(args[1], new SpeechOptions(), cancellationToken: cancel.Token))
    {
        firstCueReceived = true;
        cancel.Cancel();
    }
    throw new InvalidOperationException("File transcription ignored cancellation.");
}
catch (OperationCanceledException) when (firstCueReceived && cancel.IsCancellationRequested)
{
    Console.WriteLine("Cancellation stopped the file transcription after its first cue.");
}

if (forceCpu && (speech.RuntimeName is null || !speech.RuntimeName.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
    speech.RuntimeName.Contains("Vulkan", StringComparison.OrdinalIgnoreCase) ||
    speech.RuntimeName.Contains("DirectML", StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException($"CPU was requested but the worker reported {speech.RuntimeName}.");
}
Console.WriteLine($"Runtime: {speech.RuntimeName}. Verified {segments.Count} subtitle cues.");

async Task ExpectFileError<TException>(string path) where TException : Exception
{
    try
    {
        await foreach (var _ in files.TranscribeAsync(path, new SpeechOptions()))
        {
            throw new InvalidOperationException("An unreadable input unexpectedly produced subtitles.");
        }
    }
    catch (TException)
    {
        Console.WriteLine($"Expected media failure: {typeof(TException).Name}.");
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name} for unreadable input.");
}

sealed class ObservedProgress : IProgress<TranscriptionProgress>
{
    public List<TranscriptionProgress> Updates { get; } = [];
    public void Report(TranscriptionProgress value) => Updates.Add(value);
}
