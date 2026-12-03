using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace LocalTypeless.Core;

public static class VocabularyCsv
{
    private static readonly string[] TermColumns = ["term", "aliases", "enabled"];
    private static readonly string[] RuleColumns = ["type", "pattern", "replacement", "enabled"];

    public static List<VocabularyEntry> Import(string path, bool isRules, IReadOnlyList<VocabularyEntry> existing,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, throwOnInvalidBytes: true));
        using var parser = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        var columns = isRules ? RuleColumns : TermColumns;
        var merged = existing.ToList();
        var seen = existing.Where(entry => (entry.Kind != VocabularyEntryKind.Term) == isRules)
            .Select(EntryKey).ToHashSet();
        long record = 1;
        try
        {
            var header = (parser.ReadFields() ?? []).Select(field => field.Trim().ToLowerInvariant()).ToArray();
            if (header.Length != header.Distinct().Count() || header.Except(columns).Any() ||
                (isRules ? !header.Contains("pattern") || !header.Contains("replacement") : !header.Contains("term")))
                throw new InvalidDataException(L10n.Get("Editor.VocabularyCsvHeader", string.Join(", ", columns)));

            var first = Array.IndexOf(header, isRules ? "pattern" : "term");
            var second = Array.IndexOf(header, isRules ? "replacement" : "aliases");
            var enabledColumn = Array.IndexOf(header, "enabled");
            var typeColumn = Array.IndexOf(header, "type");
            while (!parser.EndOfData)
            {
                cancellationToken.ThrowIfCancellationRequested();
                record++;
                var fields = parser.ReadFields();
                if (fields is null || fields.Length != header.Length) throw InvalidRecord(record);

                var enabled = Field(fields, enabledColumn).Trim().ToLowerInvariant() switch
                {
                    "" or "true" or "1" => true,
                    "false" or "0" => false,
                    _ => throw InvalidRecord(record)
                };
                var kind = Field(fields, typeColumn).Trim().ToLowerInvariant() switch
                {
                    "" => isRules ? VocabularyEntryKind.LiteralRule : VocabularyEntryKind.Term,
                    "literal" => VocabularyEntryKind.LiteralRule,
                    "regex" => VocabularyEntryKind.RegexRule,
                    _ => throw InvalidRecord(record)
                };
                var entry = isRules
                    ? new VocabularyEntry { Kind = kind, Pattern = fields[first], Replacement = fields[second], Enabled = enabled }
                    : new VocabularyEntry
                    {
                        Replacement = fields[first].Trim(),
                        Aliases = Vocabulary.NormalizeAliases(Field(fields, second).Split('\n')),
                        Enabled = enabled
                    };
                if (!seen.Add(EntryKey(entry))) continue;
                try { Vocabulary.ValidateEntry(entry, merged); }
                catch (ArgumentException exception)
                {
                    throw new InvalidDataException(L10n.Get("Editor.VocabularyCsvEntryError", record, exception.Message), exception);
                }
                merged.Add(entry);
            }
        }
        catch (MalformedLineException exception) { throw InvalidRecord(record, exception); }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException(L10n.Get("Editor.VocabularyCsvEncoding"), exception);
        }
        return merged;
    }

    public static void Export(string path, bool isRules, IReadOnlyList<VocabularyEntry> entries,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        using (var writer = new StreamWriter(buffer, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true)
            { NewLine = "\r\n" })
        {
            writer.WriteLine(string.Join(',', isRules ? RuleColumns : TermColumns));
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var enabled = entry.Enabled ? "true" : "false";
                string[] fields = isRules
                    ? [entry.Kind == VocabularyEntryKind.RegexRule ? "regex" : "literal", entry.Pattern, entry.Replacement, enabled]
                    : [entry.Replacement, AliasField(entry), enabled];
                writer.WriteLine(string.Join(',', fields.Select(Quote)));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        JsonFile.WriteBytes(path, buffer.ToArray());
    }

    private static string Field(string[] fields, int index) => index < 0 ? "" : fields[index];

    private static string Quote(string field) => "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string AliasField(VocabularyEntry entry) => string.Join('\n', Vocabulary.NormalizeAliases(entry.Aliases));

    private static (VocabularyEntryKind, string, string, bool, string) EntryKey(VocabularyEntry entry) =>
        (entry.Kind, entry.Pattern, entry.Replacement, entry.Enabled, AliasField(entry));

    private static InvalidDataException InvalidRecord(long record, Exception? inner = null) =>
        new(L10n.Get("Editor.VocabularyCsvInvalidRecord", record), inner);
}
