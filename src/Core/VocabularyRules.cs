using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalTypeless.Core;

public static partial class Vocabulary
{
    public const int MaximumRuleCount = 256;
    private const int MaximumRuleFieldLength = 4096;
    private const int MaximumRuleTextLength = 256 * 1024;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(35);
    private static readonly TimeSpan RuleBudget = TimeSpan.FromMilliseconds(200);
    private static readonly ConditionalWeakTable<VocabularyEntry, CompiledRule> Rules = new();

    private sealed record ReplacementPart(string Text, int? Group = null);
    private sealed record CompiledRule(Regex? Pattern, ReplacementPart[] Parts, string? Error = null);

    public static void ValidateRule(VocabularyEntry entry)
    {
        if (Rules.GetValue(entry, CompileRule).Error is { } error) throw new ArgumentException(error);
    }

    private static CompiledRule CompileRule(VocabularyEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Pattern)) return new(null, [], L10n.Get("Core.VocabularyPatternRequired"));
        if (entry.Pattern.Length > MaximumRuleFieldLength || entry.Replacement is null || entry.Replacement.Length > MaximumRuleFieldLength)
            return new(null, [], L10n.Get("Core.VocabularyRuleTooLong", MaximumRuleFieldLength));

        try
        {
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            var pattern = entry.Kind switch
            {
                VocabularyEntryKind.LiteralRule => Regex.Escape(entry.Pattern),
                VocabularyEntryKind.RegexRule => TranslatePattern(entry.Pattern, names),
                _ => throw new FormatException(L10n.Get("Core.VocabularyRuleKind"))
            };
            var regex = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            var parts = entry.Kind == VocabularyEntryKind.LiteralRule ? [new ReplacementPart(entry.Replacement)]
                : ParseReplacement(entry.Replacement.Replace(@"\s", " ", StringComparison.Ordinal), regex.GetGroupNumbers().ToHashSet(), names);
            return new(regex, parts);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or RegexMatchTimeoutException)
        {
            return new(null, [], L10n.Get("Core.VocabularyRuleInvalid", exception.Message));
        }
    }

    // Tokenize protected spans and Python group declarations before passing the expression
    // to Regex. Generated names keep numbered references in their original order.
    [GeneratedRegex("""\\[0-7]{3}|\\[0-9]{1,2}|\\.|\\\r?\n|\[\^?\]?(?:\\.|[^\]\\])*\]|\(\?#[^)]*\)|\(\?P<(?<name>[^>]+)>|\(\?P=(?<reference>[^)]+)\)|\(\?\((?<condition>\w+)\)|\((?!\?)""", RegexOptions.CultureInvariant, 35)]
    private static partial Regex PythonPatternTokens();

    private static string TranslatePattern(string pattern, Dictionary<string, int> names)
    {
        var count = 0;
        return PythonPatternTokens().Replace(pattern, token =>
        {
            if (token.Value == "(") return "(?<" + GroupName(++count) + ">";
            if (token.Groups["name"].Success)
            {
                var name = token.Groups["name"].Value;
                if (!names.TryAdd(name, ++count)) throw InvalidGroup(name);
                return "(?<" + GroupName(count) + ">";
            }
            if (token.Groups["reference"].Success)
                return @"\k<" + GroupName(ResolveGroup(token.Groups["reference"].Value, names)) + ">";
            if (token.Groups["condition"].Success)
                return "(?(" + GroupName(ResolveGroup(token.Groups["condition"].Value, names)) + ")";
            if (token.Value == @"\Z") return @"\z";
            if (token.Length is 2 or 3 && token.Value[0] == '\\' && token.Value[1] is >= '1' and <= '9' &&
                int.TryParse(token.ValueSpan[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var group))
                return @"\k<" + GroupName(group) + ">";
            return token.Value;
        });
    }

    private static string GroupName(int group) => "VocabularyGroup" + group.ToString(CultureInfo.InvariantCulture);

    private static int ResolveGroup(string name, Dictionary<string, int> names) =>
        int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || names.TryGetValue(name, out index)
            ? index : throw InvalidGroup(name);

    private static FormatException InvalidGroup(string name) => new(L10n.Get("Core.VocabularyUnknownGroup", name));

    private static ReplacementPart[] ParseReplacement(string template, HashSet<int> groups, Dictionary<string, int> names)
    {
        var parts = new List<ReplacementPart>();
        var text = new StringBuilder();
        for (int index = 0; index < template.Length; index++)
        {
            if (template[index] != '\\')
            {
                text.Append(template[index]);
                continue;
            }

            if (++index == template.Length) throw InvalidEscape("\\");
            var escaped = template[index];
            if (escaped == 'g')
            {
                int end = index + 1 < template.Length && template[index + 1] == '<' ? template.IndexOf('>', index + 2) : -1;
                if (end < 0) throw InvalidEscape(@"\g");
                AddGroup(template[(index + 2)..end]);
                index = end;
            }
            else if (char.IsAsciiDigit(escaped))
            {
                bool octal = escaped == '0' || index + 2 < template.Length &&
                    IsOctal(escaped) && IsOctal(template[index + 1]) && IsOctal(template[index + 2]);
                if (octal)
                {
                    int start = index;
                    while (index + 1 < template.Length && index - start < 2 && IsOctal(template[index + 1])) index++;
                    int value = Convert.ToInt32(template[start..(index + 1)], 8);
                    if (value > byte.MaxValue) throw InvalidEscape(template[(start - 1)..(index + 1)]);
                    text.Append((char)value);
                }
                else
                {
                    int start = index;
                    if (index + 1 < template.Length && char.IsAsciiDigit(template[index + 1])) index++;
                    AddGroup(template[start..(index + 1)]);
                }
            }
            else
            {
                var literal = escaped switch
                {
                    '\\' => '\\', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r',
                    't' => '\t', 'v' => '\v',
                    _ when char.IsAsciiLetter(escaped) => throw InvalidEscape("\\" + escaped),
                    _ => (char?)null
                };
                if (literal is char character) text.Append(character);
                else text.Append('\\').Append(escaped);
            }
        }
        FlushText();
        return parts.ToArray();

        void AddGroup(string name)
        {
            int group = ResolveGroup(name, names);
            if (!groups.Contains(group)) throw InvalidGroup(name);
            FlushText();
            parts.Add(new("", group));
        }

        void FlushText()
        {
            if (text.Length == 0) return;
            parts.Add(new(text.ToString()));
            text.Clear();
        }
    }

    private static bool IsOctal(char value) => value is >= '0' and <= '7';

    private static FormatException InvalidEscape(string value) => new(L10n.Get("Core.VocabularyInvalidEscape", value));

    private static bool RuleBudgetExpired(long start) => Stopwatch.GetElapsedTime(start) >= RuleBudget;

    private static string ApplyRule(string text, CompiledRule rule, long start)
    {
        try
        {
            var match = rule.Pattern!.Match(text);
            if (!match.Success) return text;
            var output = new StringBuilder(text.Length);
            int position = 0;
            for (; match.Success; match = match.NextMatch())
            {
                if (RuleBudgetExpired(start) || !AppendBounded(output, text.AsSpan(position, match.Index - position))) return text;
                foreach (var part in rule.Parts)
                {
                    var replacement = part.Group is int group ? match.Groups[group].ValueSpan : part.Text.AsSpan();
                    if (!AppendBounded(output, replacement)) return text;
                }
                position = match.Index + match.Length;
            }
            return AppendBounded(output, text.AsSpan(position)) ? output.ToString() : text;
        }
        catch (RegexMatchTimeoutException) { return text; }
    }

    private static bool AppendBounded(StringBuilder output, ReadOnlySpan<char> value)
    {
        if (value.Length > MaximumRuleTextLength - output.Length) return false;
        output.Append(value);
        return true;
    }
}
