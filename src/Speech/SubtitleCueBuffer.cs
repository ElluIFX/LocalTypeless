using System.Text.RegularExpressions;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

internal sealed partial class SubtitleCueBuffer
{
    private static readonly TimeSpan ShortCueDuration = TimeSpan.FromSeconds(2.75);
    private static readonly TimeSpan MinimumCueDuration = TimeSpan.FromMilliseconds(1);
    private const int ShortCueColumns = 14;
    private SpeechSegment? _pending;

    [GeneratedRegex(@"^(?:py|pyw|js|ts|jsx|tsx|cs|cpp|h|hpp|rs|go|java|html|css|json|yaml|yml|toml|ini|xml|md|txt|exe|dll|ps1|bat|sh|onnx|gguf)(?![A-Za-z0-9_])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileExtension();

    public SpeechSegment? Append(SpeechSegment next)
    {
        var previous = _pending;
        _pending = next;
        if (previous is null) return null;

        var gap = next.Start - previous.End;
        var end = next.End > previous.End ? next.End : previous.End;
        var continuesFilename = gap <= TimeSpan.FromMilliseconds(450) && previous.Text.EndsWith('.') &&
            previous.Text.Length > 1 && char.IsAsciiLetterOrDigit(previous.Text[^2]) && FileExtension().IsMatch(next.Text);
        if (gap <= SubtitleLayout.MaximumMergeGap && ShouldMerge(previous, next, end, continuesFilename))
        {
            _pending = Merge(previous, next, end, continuesFilename);
            return null;
        }

        if (gap < TimeSpan.Zero)
        {
            var boundary = previous.Start + MinimumCueDuration;
            if (boundary < next.Start) boundary = next.Start;
            if (next.End - boundary < MinimumCueDuration)
            {
                _pending = Merge(previous, next, end, continuesFilename);
                return null;
            }
            previous = previous with { End = boundary };
            _pending = next with { Start = boundary };
        }
        return previous;
    }

    public SpeechSegment? FlushAfterSilence(TimeSpan audioThrough) =>
        _pending is { } cue && audioThrough - cue.End > SubtitleLayout.MaximumMergeGap ? Flush() : null;

    public SpeechSegment? Flush()
    {
        var cue = _pending;
        _pending = null;
        return cue;
    }

    private static bool ShouldMerge(SpeechSegment previous, SpeechSegment next, TimeSpan end, bool continuesFilename)
    {
        if (end - previous.Start > SubtitleLayout.MaximumMergedDuration) return false;
        var previousColumns = SubtitleLayout.CountColumns(previous.Text);
        var nextColumns = SubtitleLayout.CountColumns(next.Text);
        if (previousColumns + nextColumns + 1 > SubtitleLayout.MaximumMergedColumns) return false;
        return continuesFilename || !EndsSentence(previous.Text) || previousColumns < ShortCueColumns ||
            nextColumns < ShortCueColumns || previous.End - previous.Start < ShortCueDuration ||
            next.End - next.Start < ShortCueDuration;
    }

    private static bool EndsSentence(string text)
    {
        var tail = text.AsSpan().TrimEnd();
        while (!tail.IsEmpty && "\"'”’」』】)]）".Contains(tail[^1]))
            tail = tail[..^1].TrimEnd();
        return !tail.IsEmpty && "。！？.!?…".Contains(tail[^1]);
    }

    private static SpeechSegment Merge(SpeechSegment previous, SpeechSegment next, TimeSpan end, bool continuesFilename)
    {
        var space = !continuesFilename && previous.Text[^1] < '\u3000' && next.Text[0] < '\u3000' &&
            !char.IsPunctuation(next.Text[0]) ? " " : "";
        return new SpeechSegment(previous.Start, end, previous.Text + space + next.Text)
        {
            Tokens = [.. previous.Tokens, .. next.Tokens]
        };
    }
}
