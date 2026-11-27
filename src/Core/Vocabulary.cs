using System.Buffers;
using System.Text;

namespace OpenTypeless.Core;

public static class Vocabulary
{
    public static string Apply(string text, IEnumerable<VocabularyEntry> entries)
    {
        var rules = entries.Select(entry => new VocabularyEntry(entry.Recognition.Trim(), entry.Replacement.Trim()))
            .Where(entry => entry.Recognition.Length > 0 && entry.Replacement.Length > 0)
            .OrderByDescending(entry => entry.Recognition.Length)
            .ToArray();
        if (rules.Length == 0 || text.Length == 0) return text;

        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            var match = rules.FirstOrDefault(rule =>
                text.AsSpan(index).StartsWith(rule.Recognition, StringComparison.OrdinalIgnoreCase) &&
                HasBoundaryBefore(text, index, rule.Recognition) &&
                HasBoundaryAfter(text, index + rule.Recognition.Length, rule.Recognition));
            if (match is not null)
            {
                builder.Append(match.Replacement);
                index += match.Recognition.Length;
            }
            else
            {
                builder.Append(text[index++]);
            }
        }

        return builder.ToString();
    }

    public static IReadOnlyList<string> PreferredTerms(IEnumerable<VocabularyEntry> entries) => entries
        .Select(entry => entry.Replacement.Trim())
        .Where(term => term.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal static bool HasBoundaryAfter(string text, int offset, string word) => offset == text.Length ||
        !IsWesternWordCharacter(LastRune(word)) || !IsWesternWordCharacter(FirstRune(text.AsSpan(offset)));

    private static bool HasBoundaryBefore(string text, int offset, string word) => offset == 0 ||
        !IsWesternWordCharacter(FirstRune(word)) || !IsWesternWordCharacter(LastRune(text.AsSpan(0, offset)));

    private static bool IsWesternWordCharacter(Rune rune) => rune.Value == '_' ||
        Rune.IsLetterOrDigit(rune) && !IsCjk(rune);

    internal static bool IsCjk(Rune rune) => rune.Value is >= 0x3040 and <= 0x30ff or >= 0x3400 and <= 0x9fff
        or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af;

    private static Rune FirstRune(ReadOnlySpan<char> span) =>
        Rune.DecodeFromUtf16(span, out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;

    private static Rune LastRune(ReadOnlySpan<char> span) =>
        Rune.DecodeLastFromUtf16(span, out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;
}
