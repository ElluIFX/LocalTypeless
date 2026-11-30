using System.Text.Json.Serialization;

namespace LocalTypeless.Core;

public enum VocabularyEntryKind { Term, LiteralRule, RegexRule }

public sealed record VocabularyEntry
{
    public VocabularyEntryKind Kind { get; init; }
    public bool Enabled { get; init; } = true;
    public string Replacement { get; init; } = "";
    public string[] Aliases { get; init; } = [];
    public string Pattern { get; init; } = "";

    // Read the single alias stored by earlier releases. New settings write Aliases.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Recognition
    {
        get => null;
        init
        {
            if (Aliases is not { Length: > 0 } && !string.IsNullOrWhiteSpace(value)) Aliases = [value];
        }
    }
}
