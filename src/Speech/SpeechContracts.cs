namespace OpenTypeless.Speech;

public sealed record SpeechOptions(string Language = "auto", IReadOnlyList<string>? PreferredTerms = null);

public sealed record SpeechSegment(TimeSpan Start, TimeSpan End, string Text);

public sealed class SpeechRuntimeUnavailableException(Exception cause)
    : InvalidOperationException("The native speech recognition runtime could not be loaded.", cause);

public interface ISpeechRecognizer
{
    IAsyncEnumerable<SpeechSegment> RecognizeAsync(
        ReadOnlyMemory<float> mono16Khz, SpeechOptions options, CancellationToken cancellationToken = default);
}
