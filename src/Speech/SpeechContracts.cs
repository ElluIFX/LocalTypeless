using OpenTypeless.Core;

namespace OpenTypeless.Speech;

public enum SpeechTask { Dictation, File }

public sealed record SpeechOptions(
    string Language = "auto",
    IReadOnlyList<string>? PreferredTerms = null,
    SpeechTask Task = SpeechTask.Dictation,
    LocalSpeechSettings? Settings = null);

public sealed record SpeechSegment(TimeSpan Start, TimeSpan End, string Text);

public sealed class SpeechRuntimeUnavailableException(Exception cause)
    : InvalidOperationException($"The local speech recognition runtime could not be loaded. {cause.Message}", cause);

public interface ISpeechRecognizer
{
    IAsyncEnumerable<SpeechSegment> RecognizeAsync(
        ReadOnlyMemory<float> mono16Khz, SpeechOptions options, CancellationToken cancellationToken = default);
}
