using OpenTypeless.Speech;
using Whisper.net.Logger;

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

if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--cpu"))
{
    throw new ArgumentException("Supply a spoken audio fixture, a longer fixture for cancellation, and optionally --cpu.");
}

using var nativeLog = LogProvider.AddConsoleLogging(WhisperLogLevel.Info);
var models = new SpeechModelStore();
if (models.FindInstalledModel() is null)
{
    await models.InstallAsync();
}

using var speech = new WhisperSpeechRecognizer(models, preferGpu: args.Length == 2);
var files = new FileTranscription(speech);
var progress = new ObservedProgress();
var segments = new List<SpeechSegment>();
await foreach (var segment in files.TranscribeAsync(args[0], new SpeechOptions(), progress))
{
    Console.WriteLine($"[{segment.Start:g}–{segment.End:g}] {segment.Text}");
    segments.Add(segment);
}

if (segments.Count == 0 || segments.Any(segment => segment.End <= segment.Start)
    || progress.Updates.Count < 3 || progress.Updates[^1].Fraction != 1)
{
    throw new InvalidOperationException("Recognition, timestamps, or completion progress is missing.");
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

Console.WriteLine($"Runtime: {speech.RuntimeName}. Verified {segments.Count} subtitle cues.");

sealed class ObservedProgress : IProgress<TranscriptionProgress>
{
    public List<TranscriptionProgress> Updates { get; } = [];
    public void Report(TranscriptionProgress value) => Updates.Add(value);
}
