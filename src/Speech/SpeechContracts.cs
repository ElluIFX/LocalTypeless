using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public enum SpeechTask { Dictation, File }

public sealed record SpeechOptions(
    string Language = "auto",
    IReadOnlyList<string>? PreferredTerms = null,
    SpeechTask Task = SpeechTask.Dictation,
    LocalSpeechSettings? Settings = null);

public sealed record SpeechToken(TimeSpan Start, TimeSpan End, string Text);

public sealed record SpeechSegment(TimeSpan Start, TimeSpan End, string Text)
{
    public IReadOnlyList<SpeechToken> Tokens { get; init; } = [];
}

public sealed class SpeechRuntimeUnavailableException(Exception cause)
    : InvalidOperationException(L10n.Get("Core.SpeechRuntimeUnavailable", cause.Message), cause);

public interface ISpeechRecognizer
{
    IAsyncEnumerable<SpeechSegment> RecognizeAsync(
        ReadOnlyMemory<float> mono16Khz, SpeechOptions options, CancellationToken cancellationToken = default);
}
