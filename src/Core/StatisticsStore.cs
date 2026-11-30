using System.Text;

namespace LocalTypeless.Core;

public sealed record DictationStatistics(long Sessions, long Words, TimeSpan AudioDuration);

public sealed class StatisticsStore(string directory)
{
    private static readonly object Gate = new();
    private readonly string _path = Path.Combine(directory, "statistics.json");

    public DictationStatistics Load() => LoadState().Statistics;

    public DictationStatistics Record(Guid sessionId, string text, TimeSpan audioDuration)
    {
        if (sessionId == Guid.Empty) throw new ArgumentException(L10n.Get("Core.EmptySessionId"), nameof(sessionId));
        ArgumentOutOfRangeException.ThrowIfLessThan(audioDuration, TimeSpan.Zero);
        lock (Gate)
        {
            var state = LoadState();
            if (string.IsNullOrWhiteSpace(text) || state.LastSessionId == sessionId) return state.Statistics;

            var total = new DictationStatistics(state.Statistics.Sessions + 1,
                state.Statistics.Words + CountWords(text), state.Statistics.AudioDuration + audioDuration);
            JsonFile.Write(_path, new State(total, sessionId));
            return total;
        }
    }

    public static int CountWords(string text)
    {
        int count = 0;
        WordPart previous = WordPart.None;
        foreach (Rune rune in text.EnumerateRunes())
        {
            WordPart current;
            if (Vocabulary.IsCjk(rune)) current = WordPart.Cjk;
            else if (Rune.IsDigit(rune)) current = WordPart.Number;
            else if (Rune.IsLetter(rune)) current = WordPart.Word;
            else if (rune.Value is '\'' or '\u2019') current = previous;
            else current = WordPart.None;

            if (current == WordPart.Cjk || current != WordPart.None && previous != current) count++;
            previous = current;
        }

        return count;
    }

    private State LoadState() => JsonFile.Read<State>(_path) ?? new(new(0, 0, TimeSpan.Zero), null);

    private sealed record State(DictationStatistics Statistics, Guid? LastSessionId);
    private enum WordPart { None, Cjk, Word, Number }
}
