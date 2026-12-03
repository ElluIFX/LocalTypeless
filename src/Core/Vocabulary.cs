using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace LocalTypeless.Core;

public static partial class Vocabulary
{
    public static void ValidateEntry(VocabularyEntry entry, IEnumerable<VocabularyEntry> otherEntries)
    {
        if (entry.Kind == VocabularyEntryKind.Term)
        {
            if (string.IsNullOrWhiteSpace(entry.Replacement)) throw new ArgumentException(L10n.Get("Core.VocabularyTermRequired"));
            var aliases = NormalizeAliases(entry.Aliases).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (aliases.Count == 0) return;
            foreach (var other in otherEntries.Where(item => item.Kind == VocabularyEntryKind.Term))
            {
                if (string.Equals(other.Replacement, entry.Replacement, StringComparison.OrdinalIgnoreCase)) continue;
                var conflict = NormalizeAliases(other.Aliases).FirstOrDefault(aliases.Contains);
                if (conflict is not null) throw new ArgumentException(L10n.Get("Core.VocabularyAliasConflict", conflict, other.Replacement));
            }
            return;
        }

        ValidateRule(entry);
        if (otherEntries.Count(item => item.Kind != VocabularyEntryKind.Term) >= MaximumRuleCount)
            throw new ArgumentException(L10n.Get("Core.VocabularyRuleLimit", MaximumRuleCount));
        if (otherEntries.Any(item => item.Kind == entry.Kind && item.Pattern == entry.Pattern))
            throw new ArgumentException(L10n.Get("Core.VocabularyRuleExists"));
    }

    public static string Apply(string text, IEnumerable<VocabularyEntry> entries)
    {
        if (text.Length == 0 || text.Length > MaximumRuleTextLength) return text;
        var vocabulary = entries.Where(entry => entry.Enabled).ToArray();
        var corrected = ApplyAliases(text, vocabulary);
        var start = Stopwatch.GetTimestamp();
        foreach (var entry in vocabulary.Where(entry => entry.Kind != VocabularyEntryKind.Term).Take(MaximumRuleCount))
        {
            if (RuleBudgetExpired(start) || corrected.Length > MaximumRuleTextLength) break;
            var rule = Rules.GetValue(entry, CompileRule);
            if (rule.Pattern is not null) corrected = ApplyRule(corrected, rule, start);
        }
        return corrected;
    }

    private static string ApplyAliases(string text, IReadOnlyList<VocabularyEntry> entries)
    {
        var aliases = entries.Where(entry => entry.Kind == VocabularyEntryKind.Term && !string.IsNullOrWhiteSpace(entry.Replacement))
            .SelectMany(entry => NormalizeAliases(entry.Aliases).Select(alias => (Recognition: alias, Replacement: entry.Replacement.Trim())))
            .OrderByDescending(entry => entry.Recognition.Length)
            .ToLookup(entry => char.ToUpperInvariant(entry.Recognition[0]));
        if (aliases.Count == 0) return text;

        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            var match = aliases[char.ToUpperInvariant(text[index])].FirstOrDefault(rule =>
                text.AsSpan(index).StartsWith(rule.Recognition, StringComparison.OrdinalIgnoreCase) &&
                HasBoundaryBefore(text, index, rule.Recognition) &&
                HasBoundaryAfter(text, index + rule.Recognition.Length, rule.Recognition));
            if (match.Recognition is not null)
            {
                if (!AppendBounded(builder, match.Replacement)) return text;
                index += match.Recognition.Length;
            }
            else
            {
                if (builder.Length == MaximumRuleTextLength) return text;
                builder.Append(text[index++]);
            }
        }

        return builder.ToString();
    }

    public static IReadOnlyList<string> PreferredTerms(IEnumerable<VocabularyEntry> entries) => entries
        .Where(entry => entry.Enabled && entry.Kind == VocabularyEntryKind.Term && !string.IsNullOrWhiteSpace(entry.Replacement))
        .Select(entry => entry.Replacement.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static string[] NormalizeAliases(IEnumerable<string>? aliases) => (aliases ?? [])
        .Where(alias => !string.IsNullOrWhiteSpace(alias))
        .Select(alias => alias.Trim())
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
